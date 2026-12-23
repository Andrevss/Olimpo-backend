using AutoMapper;
using FluentValidation;
using Microsoft.AspNetCore.Mvc;
using Olimpo.ProductAPI.Filters;
using Olimpo.ProductAPI.Model.Context;
using Olimpo.ProductAPI.Model.DTOs;
using Olimpo.ProductAPI.Model.Entities;
using Olimpo.ProductAPI.Repository;
using Olimpo.ProductAPI.Services;

namespace Olimpo.ProductAPI.Controllers
{
    [Route("api/[controller]")]
    [ApiController]
    public class OrdersController : ControllerBase
    {
        private readonly MySQLContext _context;
        private readonly IOrderRepository _orderRepository;
        private readonly IProductRepository _productRepository;
        private readonly IStockReservationRepository _stockReservationRepository;
        private readonly IMercadoPagoService _mercadoPagoService;
        private readonly IValidator<CreateOrderDTO> _createValidator;
        private readonly IConfiguration _configuration;
        private readonly IMapper _mapper;
        private readonly ILogger<OrdersController> _logger;

        public OrdersController(
            MySQLContext context,
            IOrderRepository orderRepository,
            IProductRepository productRepository,
            IStockReservationRepository stockReservationRepository,
            IMercadoPagoService mercadoPagoService,
            IValidator<CreateOrderDTO> createValidator,
            IConfiguration configuration,
            IMapper mapper,
            ILogger<OrdersController> logger)
        {
            _context = context;
            _orderRepository = orderRepository;
            _productRepository = productRepository;
            _stockReservationRepository = stockReservationRepository;
            _mercadoPagoService = mercadoPagoService;
            _createValidator = createValidator;
            _configuration = configuration;
            _mapper = mapper;
            _logger = logger;
        }

        [HttpGet]
        [AdminApiKey]
        [ProducesResponseType(StatusCodes.Status200OK)]
        public async Task<ActionResult<IEnumerable<OrderDTO>>> GetAll()
        {
            var orders = await _orderRepository.GetAllAsync();
            return Ok(_mapper.Map<IEnumerable<OrderDTO>>(orders));
        }

        [HttpGet("{id}")]
        [AdminApiKey]
        [ProducesResponseType(StatusCodes.Status200OK)]
        [ProducesResponseType(StatusCodes.Status404NotFound)]
        public async Task<ActionResult<OrderDTO>> GetById(long id)
        {
            var order = await _orderRepository.GetByIdAsync(id);
            if (order == null)
                return NotFound(new { message = "Pedido não encontrado" });

            return Ok(_mapper.Map<OrderDTO>(order));
        }

        [HttpPost]
        [ProducesResponseType(StatusCodes.Status201Created)]
        [ProducesResponseType(StatusCodes.Status400BadRequest)]
        [ProducesResponseType(StatusCodes.Status409Conflict)]
        public async Task<ActionResult<OrderDTO>> Create([FromBody] CreateOrderDTO orderDto)
        {
            var validation = await _createValidator.ValidateAsync(orderDto);
            if (!validation.IsValid)
            {
                return BadRequest(new
                {
                    message = "Dados do pedido inválidos",
                    errors = validation.Errors.Select(e => new { field = e.PropertyName, message = e.ErrorMessage })
                });
            }

            if (orderDto.Retirada)
            {
                // Retirada não tem endereço: grava vazio (colunas são NOT NULL).
                orderDto.Cep = orderDto.Rua = orderDto.Numero = orderDto.Bairro =
                    orderDto.Cidade = orderDto.Estado = orderDto.Complemento = string.Empty;
            }
            else
            {
                orderDto.QuemRetira = null; // só faz sentido na retirada
            }

            orderDto.Observacoes = string.IsNullOrWhiteSpace(orderDto.Observacoes) ? null : orderDto.Observacoes.Trim();

            var reservationMinutes = GetReservationMinutes();
            var expiresAt = DateTime.UtcNow.AddMinutes(reservationMinutes);

            Order createdOrder;

            // ============================================
            // 1) RESERVA DE ESTOQUE + CRIAÇÃO DO PEDIDO (tudo ou nada)
            // ============================================
            await using (var transaction = await _context.Database.BeginTransactionAsync())
            {
                var orderItems = new List<OrderItem>();
                decimal totalAmount = 0;

                foreach (var item in orderDto.Items)
                {
                    var product = await _productRepository.GetByIdAsync(item.ProductId);
                    if (product == null)
                        return BadRequest(new { message = $"Produto ID {item.ProductId} não encontrado" });

                    ProductVariant? variant = null;
                    if (item.ProductVariantId.HasValue)
                    {
                        variant = product.Variants.FirstOrDefault(v => v.Id == item.ProductVariantId.Value);
                        if (variant == null)
                            return BadRequest(new { message = $"Variação ID {item.ProductVariantId.Value} não encontrada para o produto '{product.Name}'" });
                    }
                    else if (!string.IsNullOrWhiteSpace(item.Size))
                    {
                        var size = item.Size.Trim().ToUpperInvariant();
                        variant = product.Variants.FirstOrDefault(v => v.Size.ToUpper() == size);
                        if (variant == null)
                            return BadRequest(new { message = $"Tamanho '{item.Size}' não encontrado para o produto '{product.Name}'" });
                    }
                    else if (product.Variants.Any())
                    {
                        return BadRequest(new { message = $"Informe o tamanho de '{product.Name}'" });
                    }

                    // UPDATE atômico: só reserva se Stock - ReservedStock >= quantidade.
                    // Duas compras simultâneas da última peça: só uma consegue.
                    var reserved = await _productRepository.TryReserveStockAsync(product.Id, variant?.Id, item.Quantity);
                    if (!reserved)
                    {
                        // Sair do using sem Commit desfaz as reservas já feitas neste pedido.
                        return Conflict(new
                        {
                            message = variant == null
                                ? $"Estoque insuficiente para '{product.Name}'"
                                : $"Estoque insuficiente para '{product.Name}' tamanho '{variant.Size}'",
                            productId = product.Id,
                            size = variant?.Size
                        });
                    }

                    var orderItem = new OrderItem
                    {
                        ProductId = product.Id,
                        ProductVariantId = variant?.Id,
                        ProductName = product.Name,
                        Size = variant?.Size,
                        UnitPrice = product.Price, // preço sempre vem do banco, nunca do front
                        Quantity = item.Quantity,
                        TotalPrice = product.Price * item.Quantity
                    };

                    orderItems.Add(orderItem);
                    totalAmount += orderItem.TotalPrice;
                }

                var order = _mapper.Map<Order>(orderDto);
                order.OrderItems = orderItems;
                order.Total = totalAmount;
                order.Status = OrderStatus.Pendente;

                createdOrder = await _orderRepository.CreateAsync(order);

                await _stockReservationRepository.CreateRangeAsync(orderItems.Select(i => new StockReservation
                {
                    ProductId = i.ProductId,
                    ProductVariantId = i.ProductVariantId,
                    OrderId = createdOrder.Id,
                    Quantity = i.Quantity,
                    ExpireAt = expiresAt
                }).ToList());

                await transaction.CommitAsync();
            }

            // ============================================
            // 2) PREFERÊNCIA NO MERCADO PAGO (fora da transação: é uma chamada HTTP)
            // ============================================
            MercadoPagoPreference preference;
            try
            {
                preference = await _mercadoPagoService.CreatePreferenceAsync(createdOrder, expiresAt);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Erro ao criar preferência no Mercado Pago para o pedido {OrderId}", createdOrder.Id);

                await _stockReservationRepository.ReleaseOrderReservationsAsync(createdOrder.Id);
                await _orderRepository.TryUpdateStatusAsync(createdOrder.Id, OrderStatus.Cancelado, OrderStatus.Pendente);

                return StatusCode(StatusCodes.Status502BadGateway,
                    new { message = "Não foi possível gerar o link de pagamento. Tente novamente em instantes." });
            }

            await _orderRepository.UpdatePaymentInfoAsync(createdOrder.Id, mercadoPagoId: preference.Id);

            var resultDto = _mapper.Map<OrderDTO>(createdOrder);
            resultDto.PaymentUrl = preference.CheckoutUrl;

            return StatusCode(StatusCodes.Status201Created, resultDto);
        }

        [HttpPut("{id}/status")]
        [AdminApiKey]
        [ProducesResponseType(StatusCodes.Status200OK)]
        [ProducesResponseType(StatusCodes.Status404NotFound)]
        [ProducesResponseType(StatusCodes.Status400BadRequest)]
        public async Task<ActionResult<OrderDTO>> UpdateStatus(long id, [FromBody] UpdateOrderStatusDTO statusDto)
        {
            if (!await _orderRepository.ExistsAsync(id))
                return NotFound(new { message = "Pedido não encontrado" });

            if (!Enum.TryParse<OrderStatus>(statusDto.Status, true, out var status) || !Enum.IsDefined(status))
                return BadRequest(new { message = "Status inválido" });

            // "Pago" só pode ser definido pelo webhook do Mercado Pago (que também baixa o estoque).
            if (status == OrderStatus.Pago)
                return BadRequest(new { message = "O status 'Pago' é definido automaticamente pelo Mercado Pago" });

            var updatedOrder = await _orderRepository.UpdateStatusAsync(id, status);
            return Ok(_mapper.Map<OrderDTO>(updatedOrder));
        }

        private int GetReservationMinutes()
            => int.TryParse(_configuration["Checkout:ReservationMinutes"], out var minutes) && minutes > 0
                ? minutes
                : 30;
    }
}

// ============================================
// Tests/WebhookControllerTests.cs
// ============================================
using System.Text.Json;
using FluentAssertions;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Configuration;
using Moq;
using Olimpo.ProductAPI.Controllers;
using Olimpo.ProductAPI.Model.DTOs;
using Olimpo.ProductAPI.Model.Entities;
using Olimpo.ProductAPI.Repository;
using Olimpo.ProductAPI.Services;
using Xunit;

namespace Olimpo.Tests
{
    public class WebhookControllerTests
    {
        private readonly Mock<IOrderRepository> _orderRepositoryMock = new();
        private readonly Mock<IProductRepository> _productRepositoryMock = new();
        private readonly Mock<IStockReservationRepository> _stockReservationRepositoryMock = new();
        private readonly Mock<IMercadoPagoService> _mercadoPagoServiceMock = new();
        private readonly Mock<IEmailService> _emailServiceMock = new();
        private readonly Mock<ILogger<WebhooksController>> _loggerMock = new();
        private readonly Mock<IConfiguration> _configurationMock = new();
        private readonly WebhooksController _controller;

        public WebhookControllerTests()
        {
            _controller = new WebhooksController(
                _orderRepositoryMock.Object,
                _productRepositoryMock.Object,
                _stockReservationRepositoryMock.Object,
                _mercadoPagoServiceMock.Object,
                _emailServiceMock.Object,
                _configurationMock.Object,
                _loggerMock.Object
            );
        }

        // ============================================
        // PAGAMENTO APROVADO
        // ============================================

        [Fact]
        public async Task Aprovado_ComReservaAtiva_DeveMarcarPagoEConfirmarReserva()
        {
            var order = CreateFakeOrder(1, OrderStatus.Pendente, withItem: true);
            var reservation = CreateFakeReservation(10, orderId: 1, productId: 1, variantId: 5, quantity: 2);

            SetupPayment("approved");
            _orderRepositoryMock.Setup(r => r.GetByIdAsync(1)).ReturnsAsync(order);
            _orderRepositoryMock
                .Setup(r => r.TryUpdateStatusAsync(1, OrderStatus.Pago, It.IsAny<OrderStatus[]>()))
                .ReturnsAsync(true);
            _stockReservationRepositoryMock
                .Setup(r => r.GetByOrderIdAsync(1))
                .ReturnsAsync(new List<StockReservation> { reservation });
            _stockReservationRepositoryMock
                .Setup(r => r.ConfirmReservationAsync(reservation.Id))
                .ReturnsAsync(true);

            var result = await _controller.MercadoPagoWebhook(PaymentNotification());

            result.Should().BeOfType<OkResult>();
            _stockReservationRepositoryMock.Verify(r => r.ConfirmReservationAsync(reservation.Id), Times.Once);
            _productRepositoryMock.Verify(
                r => r.DecreaseStockAsync(It.IsAny<long>(), It.IsAny<long?>(), It.IsAny<int>()), Times.Never);
            _emailServiceMock.Verify(s => s.SendOrderApprovedNotificationAsync(order), Times.Once);
        }

        [Fact]
        public async Task Aprovado_PedidoJaPago_DeveIgnorar()
        {
            // Simula o segundo webhook "approved" (payment.created + payment.updated):
            // a troca atômica de status falha, então nada mais acontece.
            var order = CreateFakeOrder(1, OrderStatus.Pago, withItem: true);

            SetupPayment("approved");
            _orderRepositoryMock.Setup(r => r.GetByIdAsync(1)).ReturnsAsync(order);
            _orderRepositoryMock
                .Setup(r => r.TryUpdateStatusAsync(1, OrderStatus.Pago, It.IsAny<OrderStatus[]>()))
                .ReturnsAsync(false);

            var result = await _controller.MercadoPagoWebhook(PaymentNotification());

            result.Should().BeOfType<OkResult>();
            _stockReservationRepositoryMock.Verify(r => r.ConfirmReservationAsync(It.IsAny<long>()), Times.Never);
            _productRepositoryMock.Verify(
                r => r.DecreaseStockAsync(It.IsAny<long>(), It.IsAny<long?>(), It.IsAny<int>()), Times.Never);
            _emailServiceMock.Verify(s => s.SendOrderApprovedNotificationAsync(It.IsAny<Order>()), Times.Never);
        }

        [Fact]
        public async Task Aprovado_DepoisDaReservaExpirar_DeveBaixarEstoqueDireto()
        {
            // Cliente pagou depois de 30 min: o job já tinha liberado a reserva e cancelado o pedido.
            var order = CreateFakeOrder(1, OrderStatus.Cancelado, withItem: true);

            SetupPayment("approved");
            _orderRepositoryMock.Setup(r => r.GetByIdAsync(1)).ReturnsAsync(order);
            _orderRepositoryMock
                .Setup(r => r.TryUpdateStatusAsync(1, OrderStatus.Pago, It.IsAny<OrderStatus[]>()))
                .ReturnsAsync(true);
            _stockReservationRepositoryMock
                .Setup(r => r.GetByOrderIdAsync(1))
                .ReturnsAsync(new List<StockReservation>());

            var result = await _controller.MercadoPagoWebhook(PaymentNotification());

            result.Should().BeOfType<OkResult>();
            _productRepositoryMock.Verify(r => r.DecreaseStockAsync(1, 5, 2), Times.Once);
            _emailServiceMock.Verify(s => s.SendOrderApprovedNotificationAsync(order), Times.Once);
        }

        // ============================================
        // PAGAMENTO RECUSADO
        // ============================================

        [Fact]
        public async Task Recusado_DeveManterReservaParaNovaTentativa()
        {
            var order = CreateFakeOrder(1, OrderStatus.Pendente, withItem: true);

            SetupPayment("rejected");
            _orderRepositoryMock.Setup(r => r.GetByIdAsync(1)).ReturnsAsync(order);

            var result = await _controller.MercadoPagoWebhook(PaymentNotification());

            result.Should().BeOfType<OkResult>();
            _orderRepositoryMock.Verify(r => r.UpdatePaymentInfoAsync(1, null, "rejected"), Times.Once);
            _stockReservationRepositoryMock.Verify(r => r.ReleaseReservationAsync(It.IsAny<long>()), Times.Never);
            _orderRepositoryMock.Verify(
                r => r.TryUpdateStatusAsync(It.IsAny<long>(), It.IsAny<OrderStatus>(), It.IsAny<OrderStatus[]>()), Times.Never);
        }

        // ============================================
        // NOTIFICAÇÕES IGNORADAS / INVÁLIDAS
        // ============================================

        [Fact]
        public async Task TipoNaoEhPayment_DeveIgnorar()
        {
            var notification = new MercadoPagoNotification
            {
                Type = "merchant_order",
                Data = new NotificationData { Id = "123" }
            };

            var result = await _controller.MercadoPagoWebhook(notification);

            result.Should().BeOfType<OkResult>();
            _mercadoPagoServiceMock.Verify(s => s.GetPaymentInfoAsync(It.IsAny<string>()), Times.Never);
        }

        [Fact]
        public async Task SemPaymentId_DeveRetornarBadRequest()
        {
            var notification = new MercadoPagoNotification
            {
                Type = "payment",
                Data = new NotificationData { Id = "" }
            };

            var result = await _controller.MercadoPagoWebhook(notification);

            result.Should().BeOfType<BadRequestObjectResult>();
        }

        [Fact]
        public void Notificacao_ComIdNumerico_DeveDesserializar()
        {
            var json = """{"type":"payment","action":"payment.updated","data":{"id":123456}}""";

            var notification = JsonSerializer.Deserialize<MercadoPagoNotification>(
                json, new JsonSerializerOptions { PropertyNameCaseInsensitive = true });

            notification!.Data!.Id.Should().Be("123456");
        }

        // ============================================
        // REEMBOLSO
        // ============================================

        [Fact]
        public async Task Reembolso_DePedidoPago_DeveDevolverEstoque()
        {
            var order = CreateFakeOrder(1, OrderStatus.Pago, withItem: true);

            SetupPayment("refunded");
            _orderRepositoryMock.Setup(r => r.GetByIdAsync(1)).ReturnsAsync(order);
            _orderRepositoryMock
                .Setup(r => r.TryUpdateStatusAsync(1, OrderStatus.Cancelado,
                    It.Is<OrderStatus[]>(s => s.Contains(OrderStatus.Pago))))
                .ReturnsAsync(true);

            var result = await _controller.MercadoPagoWebhook(PaymentNotification());

            result.Should().BeOfType<OkResult>();
            _productRepositoryMock.Verify(r => r.IncreaseStockAsync(1, 5, 2), Times.Once);
        }

        [Fact]
        public async Task Reembolso_Duplicado_NaoDeveDevolverEstoqueDuasVezes()
        {
            // O pedido já foi cancelado pelo primeiro webhook de reembolso.
            var order = CreateFakeOrder(1, OrderStatus.Cancelado, withItem: true);

            SetupPayment("refunded");
            _orderRepositoryMock.Setup(r => r.GetByIdAsync(1)).ReturnsAsync(order);
            _orderRepositoryMock
                .Setup(r => r.TryUpdateStatusAsync(It.IsAny<long>(), It.IsAny<OrderStatus>(), It.IsAny<OrderStatus[]>()))
                .ReturnsAsync(false);

            var result = await _controller.MercadoPagoWebhook(PaymentNotification());

            result.Should().BeOfType<OkResult>();
            _productRepositoryMock.Verify(
                r => r.IncreaseStockAsync(It.IsAny<long>(), It.IsAny<long?>(), It.IsAny<int>()), Times.Never);
        }

        // ============================================
        // HELPERS
        // ============================================

        private void SetupPayment(string status)
        {
            _mercadoPagoServiceMock
                .Setup(s => s.GetPaymentInfoAsync("123456"))
                .ReturnsAsync(new MercadoPagoPaymentInfo
                {
                    Status = status,
                    PaymentId = "123456",
                    Amount = 199.80m,
                    ExternalReference = "1"
                });
        }

        private static MercadoPagoNotification PaymentNotification() => new()
        {
            Type = "payment",
            Data = new NotificationData { Id = "123456" }
        };

        private static Order CreateFakeOrder(long id, OrderStatus status, bool withItem)
        {
            var order = new Order
            {
                Id = id,
                NomeCompleto = "Teste",
                Email = "teste@teste.com",
                Telefone = "+5585999887766",
                Status = status,
                Total = 199.80m,
                OrderItems = new List<OrderItem>()
            };

            if (withItem)
            {
                order.OrderItems.Add(new OrderItem
                {
                    ProductId = 1,
                    ProductVariantId = 5,
                    Size = "M",
                    Quantity = 2,
                    ProductName = "Produto Teste",
                    UnitPrice = 99.90m,
                    TotalPrice = 199.80m
                });
            }

            return order;
        }

        private static StockReservation CreateFakeReservation(long id, long orderId, long productId, long? variantId, int quantity)
        {
            return new StockReservation
            {
                Id = id,
                OrderId = orderId,
                ProductId = productId,
                ProductVariantId = variantId,
                Quantity = quantity,
                ExpireAt = DateTime.UtcNow.AddMinutes(30),
                IsReleased = false
            };
        }
    }
}

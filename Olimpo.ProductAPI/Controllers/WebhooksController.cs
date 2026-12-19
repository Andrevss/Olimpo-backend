using Microsoft.AspNetCore.Mvc;
using Olimpo.ProductAPI.Model.Entities;
using Olimpo.ProductAPI.Repository;
using Olimpo.ProductAPI.Services;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Olimpo.ProductAPI.Model.DTOs;

namespace Olimpo.ProductAPI.Controllers
{
    [Route("api/[controller]")]
    [ApiController]
    public class WebhooksController : ControllerBase
    {
        private readonly IOrderRepository _orderRepository;
        private readonly IProductRepository _productRepository;
        private readonly IStockReservationRepository _stockReservationRepository;
        private readonly IMercadoPagoService _mercadoPagoService;
        private readonly IEmailService _emailService;
        private readonly IConfiguration _configuration;
        private readonly ILogger<WebhooksController> _logger;

        // Estados em que o pagamento já foi contabilizado (estoque já baixado).
        private static readonly OrderStatus[] PaidStatuses = { OrderStatus.Pago, OrderStatus.Enviado, OrderStatus.Entregue };

        // Estados a partir dos quais um pagamento aprovado pode marcar o pedido como Pago.
        // Inclui Cancelado/Rejeitado: o cliente pode pagar depois de a reserva ter expirado.
        private static readonly OrderStatus[] NotPaidStatuses = { OrderStatus.Pendente, OrderStatus.Cancelado, OrderStatus.Rejeitado };

        public WebhooksController(
            IOrderRepository orderRepository,
            IProductRepository productRepository,
            IStockReservationRepository stockReservationRepository,
            IMercadoPagoService mercadoPagoService,
            IEmailService emailService,
            IConfiguration configuration,
            ILogger<WebhooksController> logger)
        {
            _orderRepository = orderRepository;
            _productRepository = productRepository;
            _stockReservationRepository = stockReservationRepository;
            _mercadoPagoService = mercadoPagoService;
            _emailService = emailService;
            _configuration = configuration;
            _logger = logger;
        }

        // POST: api/webhooks/mercadopago
        [HttpPost("mercadopago")]
        public async Task<IActionResult> MercadoPagoWebhook([FromBody] MercadoPagoNotification notification)
        {
            try
            {
                _logger.LogInformation("📨 Webhook recebido: Type={Type}, Action={Action}, PaymentId={PaymentId}",
                    notification.Type, notification.Action, notification.Data?.Id);

                if (notification.Type != "payment")
                {
                    _logger.LogInformation("⏭️ Tipo de notificação ignorado: {Type}", notification.Type);
                    return Ok();
                }

                if (string.IsNullOrEmpty(notification.Data?.Id))
                {
                    _logger.LogWarning("⚠️ Payment ID não encontrado na notificação");
                    return BadRequest("Payment ID não encontrado");
                }

                if (!IsValidWebhookSignature(notification.Data.Id, out var signatureProblem))
                {
                    _logger.LogWarning("⚠️ Assinatura de webhook inválida para payment {PaymentId}: {Reason}",
                        notification.Data.Id, signatureProblem);
                    return Unauthorized();
                }

                // Nunca confiamos no corpo do webhook: buscamos o pagamento direto na API do Mercado Pago.
                var paymentInfo = await _mercadoPagoService.GetPaymentInfoAsync(notification.Data.Id);
                if (paymentInfo == null)
                {
                    _logger.LogWarning("⚠️ Pagamento {PaymentId} não encontrado no Mercado Pago", notification.Data.Id);
                    return NotFound();
                }

                _logger.LogInformation("💳 Pagamento {PaymentId}: Status={Status}, Amount={Amount}",
                    paymentInfo.PaymentId, paymentInfo.Status, paymentInfo.Amount);

                var externalReference = paymentInfo.ExternalReference;
                if (string.IsNullOrEmpty(externalReference))
                {
                    var payment = await GetPaymentDetailsAsync(notification.Data.Id);
                    if (payment.HasValue && payment.Value.TryGetProperty("external_reference", out var externalRef))
                        externalReference = externalRef.GetString();
                }

                if (string.IsNullOrEmpty(externalReference) || !long.TryParse(externalReference, out var orderId))
                {
                    // Pagamento que não é da loja (ou teste do painel): responde 200 para o MP não ficar reenviando.
                    _logger.LogWarning("⚠️ External reference ausente/inválido para payment {PaymentId}: {Ref}",
                        notification.Data.Id, externalReference);
                    return Ok();
                }

                var order = await _orderRepository.GetByIdAsync(orderId);
                if (order == null)
                {
                    _logger.LogWarning("⚠️ Pedido {OrderId} não encontrado", orderId);
                    return Ok();
                }

                _logger.LogInformation("📦 Processando pedido {OrderId}: Status atual={Status}", order.Id, order.Status);

                await ProcessPaymentStatusAsync(order, paymentInfo);

                return Ok();
            }
            catch (Exception ex)
            {
                // 500 faz o Mercado Pago reenviar a notificação depois. Os handlers são idempotentes.
                _logger.LogError(ex, "❌ Erro no webhook");
                return StatusCode(500);
            }
        }

        private async Task ProcessPaymentStatusAsync(Order order, MercadoPagoPaymentInfo paymentInfo)
        {
            var paymentStatus = (paymentInfo.Status ?? string.Empty).ToLowerInvariant();

            switch (paymentStatus)
            {
                case "approved":
                    await HandleApprovedPayment(order, paymentInfo);
                    break;

                case "rejected":
                case "cancelled":
                    await HandleRejectedOrCancelledPayment(order, paymentStatus);
                    break;

                case "pending":
                case "in_process":
                case "in_mediation":
                case "authorized":
                    await HandlePendingPayment(order, paymentStatus);
                    break;

                case "refunded":
                case "charged_back":
                    await HandleRefundedPayment(order, paymentStatus);
                    break;

                default:
                    _logger.LogWarning("⚠️ Status de pagamento desconhecido: {Status}", paymentStatus);
                    break;
            }
        }

        // ✅ PAGAMENTO APROVADO
        private async Task HandleApprovedPayment(Order order, MercadoPagoPaymentInfo paymentInfo)
        {
            if (order.Total > 0 && paymentInfo.Amount > 0 && paymentInfo.Amount < order.Total)
            {
                _logger.LogWarning("⚠️ Pedido {OrderId}: valor pago {Amount} menor que o total {Total}",
                    order.Id, paymentInfo.Amount, order.Total);
            }

            // Troca atômica: se dois webhooks "approved" chegarem juntos
            // (payment.created + payment.updated), só um passa daqui.
            var transitioned = await _orderRepository.TryUpdateStatusAsync(order.Id, OrderStatus.Pago, NotPaidStatuses);
            if (!transitioned)
            {
                _logger.LogInformation("⏭️ Pedido {OrderId} já estava pago, ignorando", order.Id);
                return;
            }

            await _orderRepository.UpdatePaymentInfoAsync(order.Id, paymentStatus: "approved");
            var previousStatus = order.Status;

            // Confirma cada reserva (baixa o estoque físico e zera a reserva).
            var reservations = (await _stockReservationRepository.GetByOrderIdAsync(order.Id)).ToList();
            var confirmedItems = new HashSet<(long ProductId, long? VariantId)>();

            foreach (var reservation in reservations)
            {
                if (await _stockReservationRepository.ConfirmReservationAsync(reservation.Id))
                    confirmedItems.Add((reservation.ProductId, reservation.ProductVariantId));
            }

            // Itens cuja reserva já tinha expirado (pagou depois do prazo):
            // a peça não estava mais reservada, então baixamos direto do estoque.
            foreach (var item in order.OrderItems)
            {
                if (confirmedItems.Contains((item.ProductId, item.ProductVariantId)))
                    continue;

                await _productRepository.DecreaseStockAsync(item.ProductId, item.ProductVariantId, item.Quantity);
                _logger.LogWarning("⚠️ Pedido {OrderId} (status anterior {Previous}) pago sem reserva ativa: " +
                                   "baixado {Qty}x {Product} {Size} direto do estoque. Confira se não ficou negativo.",
                    order.Id, previousStatus, item.Quantity, item.ProductName, item.Size);
            }

            order.Status = OrderStatus.Pago;
            _logger.LogInformation("✅ Pedido {OrderId} confirmado e estoque atualizado", order.Id);

            try
            {
                await _emailService.SendOrderApprovedNotificationAsync(order);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Erro ao enviar email de confirmação do pedido {OrderId}", order.Id);
            }
        }

        // ❌ PAGAMENTO RECUSADO/CANCELADO
        // No Checkout Pro o cliente pode tentar de novo (outro cartão, Pix...) no MESMO link.
        // Por isso NÃO liberamos a reserva aqui: ela continua até expirar, e o
        // StockReservationCleanupService cancela o pedido se ninguém pagar.
        private async Task HandleRejectedOrCancelledPayment(Order order, string status)
        {
            _logger.LogInformation("❌ Pagamento {Status} para pedido {OrderId} (reserva mantida até expirar)", status, order.Id);

            if (PaidStatuses.Contains(order.Status))
                return; // um pagamento recusado antigo não desfaz um pedido já pago

            await _orderRepository.UpdatePaymentInfoAsync(order.Id, paymentStatus: status);
        }

        // ⏳ PAGAMENTO PENDENTE (Pix gerado, boleto, análise...)
        private async Task HandlePendingPayment(Order order, string status)
        {
            _logger.LogInformation("⏳ Pagamento pendente para pedido {OrderId}: {Status}", order.Id, status);

            if (PaidStatuses.Contains(order.Status))
                return;

            await _orderRepository.UpdatePaymentInfoAsync(order.Id, paymentStatus: status);
        }

        // 💰 REEMBOLSO/ESTORNO
        private async Task HandleRefundedPayment(Order order, string status)
        {
            _logger.LogInformation("💰 Pagamento {Status} para pedido {OrderId}", status, order.Id);

            await _orderRepository.UpdatePaymentInfoAsync(order.Id, paymentStatus: status);

            // Pedido já pago: o estoque tinha sido baixado, então devolvemos.
            // A troca de status é atômica, então um reembolso duplicado não devolve estoque duas vezes.
            if (await _orderRepository.TryUpdateStatusAsync(order.Id, OrderStatus.Cancelado, PaidStatuses))
            {
                foreach (var item in order.OrderItems)
                {
                    await _productRepository.IncreaseStockAsync(item.ProductId, item.ProductVariantId, item.Quantity);
                    _logger.LogInformation("🔄 Estoque devolvido por reembolso - {Product} {Size}: +{Qty}",
                        item.ProductName, item.Size, item.Quantity);
                }
                return;
            }

            // Pedido ainda pendente: só libera a reserva.
            if (await _orderRepository.TryUpdateStatusAsync(order.Id, OrderStatus.Cancelado, OrderStatus.Pendente))
            {
                await _stockReservationRepository.ReleaseOrderReservationsAsync(order.Id);
            }
        }

        // ============================================
        // ASSINATURA (x-signature)
        // https://www.mercadopago.com.br/developers/pt/docs/your-integrations/notifications/webhooks
        // ============================================
        private bool IsValidWebhookSignature(string bodyDataId, out string problem)
        {
            problem = string.Empty;

            var secret = _configuration["MercadoPago:WebhookSecret"];
            var shouldValidate = bool.TryParse(_configuration["MercadoPago:ValidateWebhookSignature"], out var validateFromConfig)
                ? validateFromConfig
                : !string.IsNullOrWhiteSpace(secret);

            if (!shouldValidate)
                return true;

            if (string.IsNullOrWhiteSpace(secret))
            {
                problem = "MercadoPago:WebhookSecret não configurado";
                return false;
            }

            if (!Request.Headers.TryGetValue("x-signature", out var signatureHeaderValues) ||
                string.IsNullOrWhiteSpace(signatureHeaderValues.ToString()))
            {
                problem = "header x-signature ausente";
                return false;
            }

            // x-request-id pode não vir; nesse caso o trecho "request-id" sai do manifesto.
            Request.Headers.TryGetValue("x-request-id", out var requestIdHeaderValues);
            var requestId = requestIdHeaderValues.ToString();

            var signatureHeader = signatureHeaderValues.ToString();
            var ts = GetSignaturePart(signatureHeader, "ts");
            var receivedV1 = GetSignaturePart(signatureHeader, "v1");

            if (string.IsNullOrWhiteSpace(ts) || string.IsNullOrWhiteSpace(receivedV1))
            {
                problem = "x-signature sem ts/v1";
                return false;
            }

            // O MP assina o "data.id" da QUERY STRING (em minúsculas, se alfanumérico).
            var dataId = Request.Query.TryGetValue("data.id", out var queryDataId) && !string.IsNullOrWhiteSpace(queryDataId)
                ? queryDataId.ToString()
                : bodyDataId;
            dataId = dataId.ToLowerInvariant();

            var manifest = new StringBuilder();
            manifest.Append($"id:{dataId};");
            if (!string.IsNullOrWhiteSpace(requestId)) manifest.Append($"request-id:{requestId};");
            manifest.Append($"ts:{ts};");

            using var hmac = new HMACSHA256(Encoding.UTF8.GetBytes(secret));
            var expectedV1 = Convert.ToHexString(hmac.ComputeHash(Encoding.UTF8.GetBytes(manifest.ToString()))).ToLowerInvariant();

            var valid = CryptographicOperations.FixedTimeEquals(
                Encoding.UTF8.GetBytes(expectedV1),
                Encoding.UTF8.GetBytes(receivedV1.ToLowerInvariant()));

            if (!valid) problem = "HMAC não confere (confira o WebhookSecret do painel do MP)";
            return valid;
        }

        private static string? GetSignaturePart(string signatureHeader, string key)
        {
            foreach (var part in signatureHeader.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
            {
                var index = part.IndexOf('=');
                if (index <= 0) continue;

                if (string.Equals(part[..index].Trim(), key, StringComparison.OrdinalIgnoreCase))
                    return part[(index + 1)..].Trim();
            }

            return null;
        }

        // Fallback para buscar o external_reference direto na API do Mercado Pago.
        private async Task<JsonElement?> GetPaymentDetailsAsync(string paymentId)
        {
            try
            {
                var request = new HttpRequestMessage(HttpMethod.Get, $"https://api.mercadopago.com/v1/payments/{paymentId}");
                request.Headers.Add("Authorization", $"Bearer {_configuration["MercadoPago:AccessToken"]}");

                using var httpClient = new HttpClient();
                var response = await httpClient.SendAsync(request);
                response.EnsureSuccessStatusCode();

                var content = await response.Content.ReadAsStringAsync();
                return JsonSerializer.Deserialize<JsonElement>(content);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Erro ao buscar detalhes do pagamento {PaymentId}", paymentId);
                return null;
            }
        }
    }
}

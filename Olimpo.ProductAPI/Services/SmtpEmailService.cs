using System.Net;
using System.Net.Mail;
using System.Text;
using System.Text.Json;
using Olimpo.ProductAPI.Model.Entities;

namespace Olimpo.ProductAPI.Services
{
    public class SmtpEmailService : IEmailService
    {
        private readonly IConfiguration _configuration;
        private readonly ILogger<SmtpEmailService> _logger;
        private readonly IHttpClientFactory _httpClientFactory;

        public SmtpEmailService(IConfiguration configuration, ILogger<SmtpEmailService> logger, IHttpClientFactory httpClientFactory)
        {
            _configuration = configuration;
            _logger = logger;
            _httpClientFactory = httpClientFactory;
        }

        public async Task SendOrderApprovedNotificationAsync(Order order)
        {
            var notificationTo = _configuration["EmailSettings:NotificationTo"];
            var senderEmail = _configuration["EmailSettings:SenderEmail"];
            var senderName = _configuration["EmailSettings:SenderName"];
            senderName = string.IsNullOrWhiteSpace(senderName) ? "Olimpo" : senderName;

            if (string.IsNullOrWhiteSpace(senderEmail))
            {
                _logger.LogWarning("EmailSettings:SenderEmail não configurado. Email de notificação não enviado.");
                return;
            }

            var messages = new List<(string To, string Subject, string Body)>();

            // 1) Email administrativo
            if (!string.IsNullOrWhiteSpace(notificationTo))
                messages.Add((notificationTo, $"[OLIMPO] Pagamento aprovado - Pedido #{order.Id}", BuildAdminEmailBody(order)));

            // 2) Email do cliente
            if (!string.IsNullOrWhiteSpace(order.Email))
                messages.Add((order.Email, $"Seu pedido #{order.Id} foi confirmado - OLIMPO", BuildCustomerEmailBody(order)));

            // Brevo (API HTTP, porta 443) tem prioridade: o plano gratuito do Render
            // bloqueia as portas SMTP 25, 465 e 587, então SMTP só funciona local ou em plano pago.
            var brevoApiKey = _configuration["EmailSettings:BrevoApiKey"];
            if (!string.IsNullOrWhiteSpace(brevoApiKey))
            {
                foreach (var (to, subject, body) in messages)
                {
                    await SendViaBrevoAsync(brevoApiKey, senderEmail, senderName, to, subject, body);
                    _logger.LogInformation("Email enviado via Brevo para {EmailDestino}, pedido {OrderId}", to, order.Id);
                }
                return;
            }

            var host = _configuration["EmailSettings:SmtpHost"];
            var senderPassword = _configuration["EmailSettings:SenderPassword"];
            if (string.IsNullOrWhiteSpace(host) || string.IsNullOrWhiteSpace(senderPassword))
            {
                _logger.LogWarning("Configuração de email incompleta (nem BrevoApiKey nem SMTP). Email não enviado.");
                return;
            }

            var smtpPort = int.TryParse(_configuration["EmailSettings:SmtpPort"], out var parsedPort) ? parsedPort : 587;
            var enableSsl = !bool.TryParse(_configuration["EmailSettings:EnableSsl"], out var parsedSsl) || parsedSsl;

            using var smtpClient = new SmtpClient(host, smtpPort)
            {
                EnableSsl = enableSsl,
                Credentials = new NetworkCredential(senderEmail, senderPassword)
            };

            foreach (var (to, subject, body) in messages)
            {
                await SendViaSmtpAsync(smtpClient, senderEmail, senderName, to, subject, body);
                _logger.LogInformation("Email enviado via SMTP para {EmailDestino}, pedido {OrderId}", to, order.Id);
            }
        }

        private async Task SendViaBrevoAsync(string apiKey, string senderEmail, string senderName, string to, string subject, string body)
        {
            var payload = new
            {
                sender = new { name = senderName, email = senderEmail },
                to = new[] { new { email = to } },
                subject,
                textContent = body
            };

            using var request = new HttpRequestMessage(HttpMethod.Post, "https://api.brevo.com/v3/smtp/email")
            {
                Content = new StringContent(JsonSerializer.Serialize(payload), Encoding.UTF8, "application/json")
            };
            request.Headers.Add("api-key", apiKey);
            request.Headers.Add("accept", "application/json");

            var client = _httpClientFactory.CreateClient();
            using var response = await client.SendAsync(request);
            if (!response.IsSuccessStatusCode)
            {
                var error = await response.Content.ReadAsStringAsync();
                throw new InvalidOperationException($"Brevo respondeu {(int)response.StatusCode}: {error}");
            }
        }

        private static async Task SendViaSmtpAsync(
            SmtpClient smtpClient,
            string senderEmail,
            string senderName,
            string to,
            string subject,
            string body)
        {
            using var message = new MailMessage
            {
                From = new MailAddress(senderEmail, senderName),
                Subject = subject,
                Body = body,
                IsBodyHtml = false
            };

            message.To.Add(to);
            await smtpClient.SendMailAsync(message);
        }

        private static string BuildAdminEmailBody(Order order)
        {
            var sb = new StringBuilder();

            sb.AppendLine("Pagamento aprovado!");
            sb.AppendLine();
            sb.AppendLine($"Pedido: #{order.Id}");
            sb.AppendLine($"Cliente: {order.NomeCompleto}");
            sb.AppendLine($"Email do cliente: {order.Email}");
            sb.AppendLine($"Telefone do cliente: {order.Telefone}");
            sb.AppendLine($"Valor total: R$ {order.Total:F2}");
            sb.AppendLine();
            sb.AppendLine("Itens:");

            foreach (var item in order.OrderItems)
            {
                sb.AppendLine($"- {item.ProductName} | Qtd: {item.Quantity} | Unit: R$ {item.UnitPrice:F2} | Total: R$ {item.TotalPrice:F2}");
            }

            sb.AppendLine();

            var hasDeliveryAddress =
                !string.IsNullOrWhiteSpace(order.Cep) &&
                !string.IsNullOrWhiteSpace(order.Rua) &&
                !string.IsNullOrWhiteSpace(order.Numero) &&
                !string.IsNullOrWhiteSpace(order.Bairro) &&
                !string.IsNullOrWhiteSpace(order.Cidade) &&
                !string.IsNullOrWhiteSpace(order.Estado);

            if (hasDeliveryAddress)
            {
                sb.AppendLine("Entrega: Sim");
                sb.AppendLine($"Endereço: {order.Rua}, {order.Numero}");
                sb.AppendLine($"Bairro: {order.Bairro}");
                sb.AppendLine($"Cidade/UF: {order.Cidade} - {order.Estado}");
                sb.AppendLine($"CEP: {order.Cep}");

                if (!string.IsNullOrWhiteSpace(order.Complemento))
                {
                    sb.AppendLine($"Complemento: {order.Complemento}");
                }
            }
            else
            {
                sb.AppendLine("Entrega: Não informada (possível retirada)");
            }

            return sb.ToString();
        }

        private static string BuildCustomerEmailBody(Order order)
        {
            var sb = new StringBuilder();

            sb.AppendLine($"Olá, {order.NomeCompleto}!");
            sb.AppendLine();
            sb.AppendLine("Recebemos seu pagamento e seu pedido foi confirmado com sucesso.");
            sb.AppendLine("Obrigado por comprar com a OLIMPO.");
            sb.AppendLine();
            sb.AppendLine($"Pedido: #{order.Id}");
            sb.AppendLine($"Total pago: R$ {order.Total:F2}");
            sb.AppendLine();
            sb.AppendLine("Resumo da compra:");

            foreach (var item in order.OrderItems)
            {
                var sizeInfo = string.IsNullOrWhiteSpace(item.Size) ? string.Empty : $" | Tam: {item.Size}";
                sb.AppendLine($"- {item.ProductName}{sizeInfo} | Qtd: {item.Quantity} | R$ {item.TotalPrice:F2}");
            }

            sb.AppendLine();
            sb.AppendLine("Assim que houver atualização de envio, você será informado.");
            sb.AppendLine();
            sb.AppendLine("Atenciosamente,");
            sb.AppendLine("Equipe OLIMPO");

            return sb.ToString();
        }
    }
}
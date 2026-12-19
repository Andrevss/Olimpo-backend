using Olimpo.ProductAPI.Model.Entities;

namespace Olimpo.ProductAPI.Services
{
    public interface IMercadoPagoService
    {
        /// <summary>
        /// Cria a preferência de pagamento (Checkout Pro). O link expira em <paramref name="expiresAtUtc"/>,
        /// que deve ser o mesmo horário em que a reserva de estoque expira.
        /// </summary>
        Task<MercadoPagoPreference> CreatePreferenceAsync(Order order, DateTime expiresAtUtc);
        Task<MercadoPagoPaymentInfo> GetPaymentInfoAsync(string paymentId);
    }

    public class MercadoPagoPreference
    {
        public string Id { get; set; } = string.Empty;
        public string CheckoutUrl { get; set; } = string.Empty;
    }

    public class MercadoPagoPaymentInfo
    {
        public string Status { get; set; } = string.Empty; 
        public string PaymentId { get; set; } = string.Empty;
        public decimal Amount { get; set; }
        public string? ExternalReference { get; set; }
    }
}

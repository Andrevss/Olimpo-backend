using Olimpo.ProductAPI.Model.Entities;

namespace Olimpo.ProductAPI.Repository
{
    public interface IOrderRepository
    {
        Task<IEnumerable<Order>> GetAllAsync();
        Task<Order?> GetByIdAsync(long id);
        Task<Order> CreateAsync(Order order);
        Task<Order> UpdateStatusAsync(long id, OrderStatus status);
        Task<bool> ExistsAsync(long id);
        Task<Order?> GetByMercadoPagoIdAsync(string mercadoPagoId);

        /// <summary>
        /// Troca o status de forma atômica, só se o status atual estiver em <paramref name="allowedFrom"/>.
        /// Retorna false se outra requisição já mudou o pedido (ex.: webhook duplicado).
        /// </summary>
        Task<bool> TryUpdateStatusAsync(long id, OrderStatus newStatus, params OrderStatus[] allowedFrom);

        Task UpdatePaymentInfoAsync(long id, string? mercadoPagoId = null, string? paymentStatus = null);
    }
}

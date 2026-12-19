using Olimpo.ProductAPI.Model.Entities;

namespace Olimpo.ProductAPI.Repository
{
    public interface IStockReservationRepository
    {
        Task<StockReservation> CreateAsync(StockReservation reservation);
        Task CreateRangeAsync(IEnumerable<StockReservation> reservations);
        Task<IEnumerable<StockReservation>> GetByOrderIdAsync(long orderId);
        Task<IEnumerable<StockReservation>> GetExpiredReservationsAsync();

        /// <summary>
        /// Libera a reserva e devolve as unidades para "disponível".
        /// Retorna false se a reserva já tinha sido liberada/confirmada antes
        /// (idempotente: chamar duas vezes não devolve estoque em dobro).
        /// </summary>
        Task<bool> ReleaseReservationAsync(long reservationId);

        /// <summary>
        /// Pagamento aprovado: fecha a reserva e baixa o estoque físico.
        /// Retorna false se a reserva já tinha sido liberada/confirmada antes.
        /// </summary>
        Task<bool> ConfirmReservationAsync(long reservationId);

        Task<int> ReleaseOrderReservationsAsync(long orderId);
    }
}

using Microsoft.EntityFrameworkCore;
using Olimpo.ProductAPI.Model.Context;
using Olimpo.ProductAPI.Model.Entities;

namespace Olimpo.ProductAPI.Repository
{
    public class StockReservationRepository : IStockReservationRepository
    {
        private readonly MySQLContext _context;

        public StockReservationRepository(MySQLContext context)
        {
            _context = context;
        }

        public async Task<StockReservation> CreateAsync(StockReservation reservation)
        {
            _context.StockReservation.Add(reservation);
            await _context.SaveChangesAsync();
            return reservation;
        }

        public async Task CreateRangeAsync(IEnumerable<StockReservation> reservations)
        {
            _context.StockReservation.AddRange(reservations);
            await _context.SaveChangesAsync();
        }

        public async Task<IEnumerable<StockReservation>> GetByOrderIdAsync(long orderId)
        {
            return await _context.StockReservation
                .AsNoTracking()
                .Where(sr => sr.OrderId == orderId && !sr.IsReleased)
                .ToListAsync();
        }

        public async Task<IEnumerable<StockReservation>> GetExpiredReservationsAsync()
        {
            var now = DateTime.UtcNow;
            return await _context.StockReservation
                .AsNoTracking()
                .Where(sr => !sr.IsReleased && sr.ExpireAt < now)
                .ToListAsync();
        }

        public Task<bool> ReleaseReservationAsync(long reservationId)
            => CloseReservationAsync(reservationId, decreasePhysicalStock: false);

        public Task<bool> ConfirmReservationAsync(long reservationId)
            => CloseReservationAsync(reservationId, decreasePhysicalStock: true);

        public async Task<int> ReleaseOrderReservationsAsync(long orderId)
        {
            var ids = await _context.StockReservation
                .Where(sr => sr.OrderId == orderId && !sr.IsReleased)
                .Select(sr => sr.Id)
                .ToListAsync();

            var released = 0;
            foreach (var id in ids)
            {
                if (await ReleaseReservationAsync(id)) released++;
            }
            return released;
        }

        /// <summary>
        /// Fecha a reserva de forma atômica:
        /// 1) marca IsReleased = true SOMENTE se ainda estava aberta (UPDATE ... WHERE IsReleased = 0);
        /// 2) só quem conseguiu fechar (1 linha afetada) mexe no estoque.
        /// Assim, webhooks duplicados ou o job de limpeza rodando ao mesmo tempo
        /// nunca descontam/devolvem estoque duas vezes.
        /// </summary>
        private async Task<bool> CloseReservationAsync(long reservationId, bool decreasePhysicalStock)
        {
            var ownsTransaction = _context.Database.CurrentTransaction == null;
            var transaction = ownsTransaction ? await _context.Database.BeginTransactionAsync() : null;

            try
            {
                var now = DateTime.UtcNow;

                var closed = await _context.StockReservation
                    .Where(sr => sr.Id == reservationId && !sr.IsReleased)
                    .ExecuteUpdateAsync(s => s
                        .SetProperty(sr => sr.IsReleased, true)
                        .SetProperty(sr => sr.UpdatedAt, now));

                if (closed == 0)
                {
                    if (transaction != null) await transaction.RollbackAsync();
                    return false;
                }

                var reservation = await _context.StockReservation
                    .AsNoTracking()
                    .FirstAsync(sr => sr.Id == reservationId);

                var qty = reservation.Quantity;
                var stockDelta = decreasePhysicalStock ? qty : 0;

                if (reservation.ProductVariantId.HasValue)
                {
                    await _context.ProductVariants
                        .Where(v => v.Id == reservation.ProductVariantId.Value)
                        .ExecuteUpdateAsync(s => s
                            .SetProperty(v => v.ReservedStock, v => v.ReservedStock - qty)
                            .SetProperty(v => v.Stock, v => v.Stock - stockDelta)
                            .SetProperty(v => v.UpdatedAt, now));

                    // O total do produto acompanha as variações (só o estoque físico).
                    if (decreasePhysicalStock)
                    {
                        await _context.Products
                            .Where(p => p.Id == reservation.ProductId)
                            .ExecuteUpdateAsync(s => s
                                .SetProperty(p => p.Stock, p => p.Stock - qty)
                                .SetProperty(p => p.UpdatedAt, now));
                    }
                }
                else
                {
                    await _context.Products
                        .Where(p => p.Id == reservation.ProductId)
                        .ExecuteUpdateAsync(s => s
                            .SetProperty(p => p.ReservedStock, p => p.ReservedStock - qty)
                            .SetProperty(p => p.Stock, p => p.Stock - stockDelta)
                            .SetProperty(p => p.UpdatedAt, now));
                }

                if (transaction != null) await transaction.CommitAsync();
                return true;
            }
            catch
            {
                if (transaction != null) await transaction.RollbackAsync();
                throw;
            }
            finally
            {
                if (transaction != null) await transaction.DisposeAsync();
            }
        }
    }
}

using Olimpo.ProductAPI.Model.Entities;
using Olimpo.ProductAPI.Model.Context;
using Microsoft.EntityFrameworkCore;
using System.Linq.Expressions;

namespace Olimpo.ProductAPI.Repository
{
    public class OrderRepository : IOrderRepository
    {
        private readonly MySQLContext _context;

        public OrderRepository(MySQLContext context)
        {
            _context = context;
        }

        public async Task<IEnumerable<Order>> GetAllAsync()
        {
            return await _context.Orders
                .Include(o => o.OrderItems)
                .ThenInclude(oi => oi.Product)
                .Include(o => o.OrderItems)
                .ThenInclude(oi => oi.ProductVariant)
                .OrderByDescending(o => o.CreatedAt)
                .ToListAsync();
        }

        public async Task<Order?> GetByIdAsync(long id)
        {
            return await _context.Orders
                .Include(o => o.OrderItems)
                .ThenInclude(oi => oi.Product)
                .Include(o => o.OrderItems)
                .ThenInclude(oi => oi.ProductVariant)
                .FirstOrDefaultAsync(o => o.Id == id);
        }

        public async Task<Order?> GetByMercadoPagoIdAsync(string mercadoPagoId)
        {
            return await _context.Orders
                .Include(o => o.OrderItems)
                .ThenInclude(oi => oi.ProductVariant)
                .FirstOrDefaultAsync(o => o.MercadoPagoId == mercadoPagoId);
        }

        public async Task<Order> CreateAsync(Order order)
        {
            _context.Orders.Add(order);
            await _context.SaveChangesAsync();
            return (await GetByIdAsync(order.Id))!;
        }

        public async Task<Order> UpdateStatusAsync(long id, OrderStatus status)
        {
            var order = await GetByIdAsync(id);
            if (order == null)
                throw new KeyNotFoundException("Pedido não encontrado");
            // A entidade já está rastreada: basta alterar e salvar.
            // NÃO usar _context.Orders.Update(order): ele marca o grafo inteiro
            // (itens, produtos, variações) como modificado e regrava Stock/ReservedStock
            // com valores lidos antes — sobrescrevendo baixas/reservas feitas no meio tempo.
            order.Status = status;
            order.UpdatedAt = DateTime.UtcNow;
            await _context.SaveChangesAsync();
            return order;
        }

        public async Task<bool> ExistsAsync(long id)
        {
            return await _context.Orders.AnyAsync(o => o.Id == id);
        }

        public async Task<bool> TryUpdateStatusAsync(long id, OrderStatus newStatus, params OrderStatus[] allowedFrom)
        {
            if (allowedFrom.Length == 0) return false;

            // Monta "Status = A OR Status = B ..." com constantes, em vez de Contains(),
            // para gerar um SQL simples (IN/OR) em qualquer banco compatível com MySQL.
            var param = Expression.Parameter(typeof(Order), "o");
            // (int)o.Status == (int)X — igual ao que o compilador gera para "o.Status == X"
            var statusProp = Expression.Convert(Expression.Property(param, nameof(Order.Status)), typeof(int));
            Expression body = Expression.Equal(statusProp, Expression.Constant((int)allowedFrom[0]));
            foreach (var st in allowedFrom.Skip(1))
                body = Expression.OrElse(body, Expression.Equal(statusProp, Expression.Constant((int)st)));
            var statusFilter = Expression.Lambda<Func<Order, bool>>(body, param);

            var now = DateTime.UtcNow;
            var affected = await _context.Orders
                .Where(o => o.Id == id)
                .Where(statusFilter)
                .ExecuteUpdateAsync(s => s
                    .SetProperty(o => o.Status, newStatus)
                    .SetProperty(o => o.UpdatedAt, now));

            return affected == 1;
        }

        public async Task UpdatePaymentInfoAsync(long id, string? mercadoPagoId = null, string? paymentStatus = null)
        {
            var now = DateTime.UtcNow;

            if (mercadoPagoId != null)
            {
                await _context.Orders.Where(o => o.Id == id)
                    .ExecuteUpdateAsync(s => s
                        .SetProperty(o => o.MercadoPagoId, mercadoPagoId)
                        .SetProperty(o => o.UpdatedAt, now));
            }

            if (paymentStatus != null)
            {
                await _context.Orders.Where(o => o.Id == id)
                    .ExecuteUpdateAsync(s => s
                        .SetProperty(o => o.MercadoPagoPaymentStatus, paymentStatus)
                        .SetProperty(o => o.UpdatedAt, now));
            }
        }
    }
}

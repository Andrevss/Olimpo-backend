using Microsoft.EntityFrameworkCore;
using Olimpo.ProductAPI.Model.Context;
using Olimpo.ProductAPI.Model.Entities;

namespace Olimpo.ProductAPI.Repository
{
    public class ProductRepository : IProductRepository
    {
        private readonly MySQLContext _context;


        public ProductRepository(MySQLContext context)
        {
            _context = context;
        }

        public async Task<IEnumerable<Product>> GetAllAsync()
        {
            return await _context.Products
                .Include(p => p.Category)
                .Include(p => p.Variants)
                .Where(p => p.IsActive)
                .ToListAsync();
        }

        public async Task<Product?> GetByIdAsync(long id)
        {
            return await _context.Products
                .Include(p => p.Category)
                .Include(p => p.Variants)
                .FirstOrDefaultAsync(p => p.Id == id && p.IsActive);
        }

        public async Task<IEnumerable<Product>> GetByCategoryIdAsync(long categoryId)
        {
            return await _context.Products
                .Include(p => p.Category)
                .Include(p => p.Variants)
                .Where(p => p.CategoryId == categoryId && p.IsActive)
                .ToListAsync();
        }

        public async Task<Product> CreateAsync(Product product)
        {
            _context.Products.Add(product);
            await _context.SaveChangesAsync();
            return product;
        }

        public async Task UpdateAsync(Product product)
        {
            product.UpdatedAt = DateTime.UtcNow;
            _context.Products.Update(product);

            // ReservedStock só é alterado pelas operações atômicas (reserva/liberação).
            // Não regravamos o valor lido aqui, que pode estar desatualizado.
            _context.Entry(product).Property(p => p.ReservedStock).IsModified = false;
            foreach (var variant in product.Variants)
            {
                var entry = _context.Entry(variant);
                if (entry.State == EntityState.Modified)
                    entry.Property(v => v.ReservedStock).IsModified = false;
            }

            await _context.SaveChangesAsync();
        }

        public async Task<bool> DeleteAsync(Product product)
        {
            product.IsActive = false; // entidade rastreada: só IsActive é gravado
            product.UpdatedAt = DateTime.UtcNow;
            var affectedRows = await _context.SaveChangesAsync();
            return affectedRows > 0;
        }

        public async Task<bool> ExistsAsync(long id)
        {
            return await _context.Products.AnyAsync(p => p.Id == id && p.IsActive);
        }

        public async Task<ProductVariant?> GetVariantByIdAsync(long variantId)
        {
            return await _context.ProductVariants
                .Include(v => v.Product)
                .FirstOrDefaultAsync(v => v.Id == variantId && v.Product.IsActive);
        }

        public async Task<ProductVariant?> GetVariantByProductAndSizeAsync(long productId, string size)
        {
            var normalizedSize = size.Trim().ToUpperInvariant();

            return await _context.ProductVariants
                .Include(v => v.Product)
                .FirstOrDefaultAsync(v => v.ProductId == productId && v.Size.ToUpper() == normalizedSize && v.Product.IsActive);
        }

        public async Task UpdateVariantAsync(ProductVariant variant)
        {
            variant.UpdatedAt = DateTime.UtcNow;
            _context.ProductVariants.Update(variant);
            _context.Entry(variant).Property(v => v.ReservedStock).IsModified = false;
            await _context.SaveChangesAsync();
        }

        public async Task<bool> TryReserveStockAsync(long productId, long? variantId, int quantity)
        {
            if (quantity <= 0) return false;
            var now = DateTime.UtcNow;

            int affected;
            if (variantId.HasValue)
            {
                affected = await _context.ProductVariants
                    .Where(v => v.Id == variantId.Value
                                && v.ProductId == productId
                                && v.Stock - v.ReservedStock >= quantity)
                    .ExecuteUpdateAsync(s => s
                        .SetProperty(v => v.ReservedStock, v => v.ReservedStock + quantity)
                        .SetProperty(v => v.UpdatedAt, now));
            }
            else
            {
                affected = await _context.Products
                    .Where(p => p.Id == productId
                                && p.IsActive
                                && p.Stock - p.ReservedStock >= quantity)
                    .ExecuteUpdateAsync(s => s
                        .SetProperty(p => p.ReservedStock, p => p.ReservedStock + quantity)
                        .SetProperty(p => p.UpdatedAt, now));
            }

            return affected == 1;
        }

        public Task DecreaseStockAsync(long productId, long? variantId, int quantity)
            => AdjustPhysicalStockAsync(productId, variantId, -quantity);

        public Task IncreaseStockAsync(long productId, long? variantId, int quantity)
            => AdjustPhysicalStockAsync(productId, variantId, quantity);

        // Ajusta o estoque físico da variação (se houver) e mantém o total do produto em sincronia.
        private async Task AdjustPhysicalStockAsync(long productId, long? variantId, int delta)
        {
            var now = DateTime.UtcNow;

            if (variantId.HasValue)
            {
                await _context.ProductVariants
                    .Where(v => v.Id == variantId.Value)
                    .ExecuteUpdateAsync(s => s
                        .SetProperty(v => v.Stock, v => v.Stock + delta)
                        .SetProperty(v => v.UpdatedAt, now));
            }

            await _context.Products
                .Where(p => p.Id == productId)
                .ExecuteUpdateAsync(s => s
                    .SetProperty(p => p.Stock, p => p.Stock + delta)
                    .SetProperty(p => p.UpdatedAt, now));
        }
    }
}

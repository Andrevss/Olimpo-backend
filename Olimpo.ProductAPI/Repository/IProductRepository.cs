using Olimpo.ProductAPI.Model.Entities;

namespace Olimpo.ProductAPI.Repository
{
    public interface IProductRepository
    {
        Task<IEnumerable<Product>> GetAllAsync();
        Task<Product?> GetByIdAsync(long id);
        Task<Product> CreateAsync(Product product);
        Task UpdateAsync(Product product);
        Task<bool> DeleteAsync(Product product);
        Task<bool> ExistsAsync(long id);
        Task<IEnumerable<Product>> GetByCategoryIdAsync(long categoryId);
        Task<ProductVariant?> GetVariantByIdAsync(long variantId);
        Task<ProductVariant?> GetVariantByProductAndSizeAsync(long productId, string size);
        Task UpdateVariantAsync(ProductVariant variant);

        // ============================================
        // OPERAÇÕES ATÔMICAS DE ESTOQUE
        // Executadas direto no banco (UPDATE ... WHERE ...), sem ler e
        // regravar a entidade, para que duas requisições simultâneas
        // não sobrescrevam uma à outra.
        // ============================================

        /// <summary>
        /// Reserva <paramref name="quantity"/> unidades somente se houver estoque disponível
        /// (Stock - ReservedStock >= quantity). Retorna false se não houver.
        /// </summary>
        Task<bool> TryReserveStockAsync(long productId, long? variantId, int quantity);

        /// <summary>
        /// Baixa estoque físico sem mexer em reservas (usado quando o pagamento
        /// chega depois que a reserva já expirou).
        /// </summary>
        Task DecreaseStockAsync(long productId, long? variantId, int quantity);

        /// <summary>
        /// Devolve unidades ao estoque físico (reembolso/estorno).
        /// </summary>
        Task IncreaseStockAsync(long productId, long? variantId, int quantity);
    }
}

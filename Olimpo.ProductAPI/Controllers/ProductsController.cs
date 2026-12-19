using AutoMapper;
using Microsoft.AspNetCore.Mvc;
using Olimpo.ProductAPI.Filters;
using Olimpo.ProductAPI.Model.DTOs;
using Olimpo.ProductAPI.Model.Entities;
using Olimpo.ProductAPI.Repository;

namespace Olimpo.ProductAPI.Controllers
{
    [Route("api/[controller]")]
    [ApiController]
    public class ProductsController : ControllerBase
    {
        private readonly IProductRepository _repository;
        private readonly IMapper _mapper;
        private readonly ICategoryRepository _categoryRepository;

        public ProductsController(IProductRepository repository, IMapper mapper, ICategoryRepository categoryRepository)
        {
            _repository = repository;
            _mapper = mapper;
            _categoryRepository = categoryRepository;
        }

        [HttpGet]
        [ProducesResponseType(StatusCodes.Status200OK)]
        public async Task<ActionResult<IEnumerable<ProductDTO>>> GetAll()
        {
            var products = await _repository.GetAllAsync();
            var productsDto = _mapper.Map<IEnumerable<ProductDTO>>(products);
            return Ok(productsDto);

        }

        [HttpGet("{id}")]
        [ProducesResponseType(StatusCodes.Status200OK)]
        [ProducesResponseType(StatusCodes.Status404NotFound)]
        public async Task<ActionResult<ProductDTO>> GetById(long id)
        {
            var product = await _repository.GetByIdAsync(id);
            if (product == null)
            {
                return NotFound(new { message = "Produto não encontrado" });
            }
            var productDto = _mapper.Map<ProductDTO>(product);
            return Ok(productDto);
        }

        [HttpGet("category/{categoryId}")]
        [ProducesResponseType(StatusCodes.Status200OK)]
        public async Task<ActionResult<IEnumerable<ProductDTO>>> GetByCategoryId(long categoryId)
        {
            var products = await _repository.GetByCategoryIdAsync(categoryId);
            var productsDto = _mapper.Map<IEnumerable<ProductDTO>>(products);
            return Ok(productsDto);
        }

        [HttpPost]
        [AdminApiKey]
        [ProducesResponseType(StatusCodes.Status201Created)]
        [ProducesResponseType(StatusCodes.Status400BadRequest)]
        public async Task<ActionResult<ProductDTO>> Create([FromBody] CreateProductDTO productCreateDto)
        {
            var categoryExists = await _categoryRepository.ExistsAsync(productCreateDto.CategoryId);
            if (!categoryExists)
            {
                return BadRequest(new { message = "Categoria inválida" });
            }
            var product = _mapper.Map<Product>(productCreateDto);

            if (productCreateDto.Variants.Any())
            {
                product.Variants = _mapper.Map<List<ProductVariant>>(productCreateDto.Variants);
                foreach (var v in product.Variants) v.Size = v.Size.Trim().ToUpperInvariant();
                product.Stock = product.Variants.Sum(v => v.Stock);
            }

            var createdProduct = await _repository.CreateAsync(product);
            var productDto = _mapper.Map<ProductDTO>(createdProduct);
            return CreatedAtAction(nameof(GetById), new { id = productDto.Id }, productDto);
        }

        [HttpPut("{id}")]
        [AdminApiKey]
        [ProducesResponseType(StatusCodes.Status200OK)]
        [ProducesResponseType(StatusCodes.Status404NotFound)]
        [ProducesResponseType(StatusCodes.Status400BadRequest)]
        public async Task<ActionResult<ProductDTO>> Update(long id, [FromBody] CreateProductDTO productUpdateDto)
        {
            var existingProduct = await _repository.GetByIdAsync(id);
            if (existingProduct == null)
            {
                return NotFound(new { message = "Produto não encontrado" });
            }

            if (!await _categoryRepository.ExistsAsync(productUpdateDto.CategoryId))
            {
                return BadRequest(new { message = "Categoria inválida" });
            }
            existingProduct.Name = productUpdateDto.Name;
            existingProduct.Description = productUpdateDto.Description;
            existingProduct.Price = productUpdateDto.Price;
            existingProduct.Stock = productUpdateDto.Stock;
            existingProduct.ImageUrl = productUpdateDto.ImageUrl;
            existingProduct.CategoryId = productUpdateDto.CategoryId;

            if (productUpdateDto.Variants.Any())
            {
                // Atualiza as variações NO LUGAR. Antes era Variants.Clear() + recriar, o que:
                //  - tentava apagar variações referenciadas por order_items/stock_reservations (erro de FK);
                //  - zerava o ReservedStock de pedidos em andamento.
                var incoming = productUpdateDto.Variants
                    .GroupBy(v => v.Size.Trim().ToUpperInvariant())
                    .ToDictionary(g => g.Key, g => g.Last().Stock);

                foreach (var variant in existingProduct.Variants)
                {
                    var key = variant.Size.Trim().ToUpperInvariant();
                    // Tamanho que saiu da lista: não apaga (histórico de pedidos), só zera o estoque.
                    variant.Stock = incoming.TryGetValue(key, out var stock) ? stock : 0;
                    variant.UpdatedAt = DateTime.UtcNow;
                    incoming.Remove(key);
                }

                foreach (var (size, stock) in incoming)
                {
                    existingProduct.Variants.Add(new ProductVariant { Size = size, Stock = stock });
                }

                existingProduct.Stock = existingProduct.Variants.Sum(v => v.Stock);
            }

            if (existingProduct.Variants.Any(v => v.Stock < v.ReservedStock) || existingProduct.Stock < existingProduct.ReservedStock)
            {
                return BadRequest(new { message = "O estoque não pode ficar menor que a quantidade reservada em pedidos pendentes" });
            }

            await _repository.UpdateAsync(existingProduct);
            return Ok(_mapper.Map<ProductDTO>(existingProduct));
        }

        [HttpDelete("{id}")]
        [AdminApiKey]
        [ProducesResponseType(StatusCodes.Status204NoContent)]
        [ProducesResponseType(StatusCodes.Status404NotFound)]
        public async Task<ActionResult> Delete(long id)
        {
            var existingProduct = await _repository.GetByIdAsync(id);
            if (existingProduct == null)
            {
                return NotFound(new { message = "Produto não encontrado" });
            }
            await _repository.DeleteAsync(existingProduct);
            return NoContent();
        }
    }
}

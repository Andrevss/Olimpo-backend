-- ============================================================
-- Carga inicial do catálogo da OLIMPO
-- Rode DEPOIS de aplicar as migrations (dotnet ef database update).
--
-- IMPORTANTE: os IDs 1, 2 e 3 precisam bater com os ids de
-- frontend/src/data/products.js — é por eles que o carrinho
-- identifica o produto ao criar o pedido.
--
-- >>> AJUSTE AS QUANTIDADES (Stock) PARA O SEU ESTOQUE REAL <<<
-- ============================================================

INSERT INTO categories (Id, Name, Description, IsActive, CreatedAt)
VALUES (1, 'Camisas', 'Regatas e oversized', 1, UTC_TIMESTAMP());

INSERT INTO products (Id, Name, Description, Price, Stock, ReservedStock, ImageUrl, IsActive, CategoryId, CreatedAt) VALUES
  (1, 'Regata Hellcife',             'Regata com estampa de tubarão',           89.90, 0, 0, '', 1, 1, UTC_TIMESTAMP()),
  (2, 'Oversized Pantera Negra',     'Camisa oversized Pantera Negra',          99.90, 0, 0, '', 1, 1, UTC_TIMESTAMP()),
  (3, 'Oversized Ronaldinho Gaúcho', 'Camisa oversized Ronaldinho Gaúcho',      99.90, 0, 0, '', 1, 1, UTC_TIMESTAMP());

-- Estoque por tamanho (P, M, G, GG). 0 = esgotado.
INSERT INTO product_variants (ProductId, Size, Stock, ReservedStock, CreatedAt) VALUES
  (1, 'P', 0, 0, UTC_TIMESTAMP()), (1, 'M', 0, 0, UTC_TIMESTAMP()), (1, 'G', 0, 0, UTC_TIMESTAMP()), (1, 'GG', 0, 0, UTC_TIMESTAMP()),
  (2, 'P', 0, 0, UTC_TIMESTAMP()), (2, 'M', 5, 0, UTC_TIMESTAMP()), (2, 'G', 5, 0, UTC_TIMESTAMP()), (2, 'GG', 0, 0, UTC_TIMESTAMP()),
  (3, 'P', 5, 0, UTC_TIMESTAMP()), (3, 'M', 5, 0, UTC_TIMESTAMP()), (3, 'G', 5, 0, UTC_TIMESTAMP()), (3, 'GG', 0, 0, UTC_TIMESTAMP());

-- Total do produto = soma das variações
UPDATE products p
SET p.Stock = (SELECT COALESCE(SUM(v.Stock), 0) FROM product_variants v WHERE v.ProductId = p.Id);

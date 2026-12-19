# Olimpo Backend (`APIOlimpo`)

API em `.NET 8` para e-commerce com:
- catálogo de produtos e categorias
- criação de pedidos
- integração com Mercado Pago
- webhook para atualização de status de pagamento
- reserva/liberação automática de estoque
- envio de e-mail de confirmação

## Estrutura

- `Olimpo.ProductAPI` - API principal
- `Olimpo.Tests` - testes automatizados (`xUnit`)

## Stack

- `.NET 8` / `ASP.NET Core Web API`
- `Entity Framework Core` + `Pomelo` (MySQL)
- `AutoMapper`
- `Swagger`
- `Mercado Pago API`

## Pré-requisitos

- `.NET SDK 8`
- MySQL

## Configuração local

1. Copie os exemplos de configuração:
   - `Olimpo.ProductAPI/appsettings.Example.json` -> `Olimpo.ProductAPI/appsettings.json`
   - `Olimpo.ProductAPI/appsettings.Development.Example.json` -> `Olimpo.ProductAPI/appsettings.Development.json`
2. Preencha credenciais locais (DB, Mercado Pago e SMTP).
3. Aplique migrations no banco.
4. Execute a API.

## Banco e catálogo

1. Aplique as migrations: `dotnet ef database update --project Olimpo.ProductAPI`
2. Rode `database/seed.sql` (ajuste antes as quantidades por tamanho).
   Os IDs dos produtos precisam ser os mesmos de `frontend/src/data/products.js`.
3. Para bancos compatíveis com MySQL (ex.: TiDB), defina `Database:ServerVersion` (ex.: `8.0.11-mysql`).

## Configurações importantes

| Chave | Para quê |
|---|---|
| `AppUrl` | URL **pública** da API (o Mercado Pago chama `AppUrl/api/webhooks/mercadopago`) |
| `MercadoPago:SuccessUrl/FailureUrl/PendingUrl` | Páginas do front. Precisam ser públicas (não use `localhost`) |
| `MercadoPago:WebhookSecret` | Assinatura secreta do painel do MP (Suas integrações > Webhooks) |
| `Checkout:ReservationMinutes` | Tempo de reserva do estoque **e** de validade do link de pagamento (padrão 30) |
| `Admin:ApiKey` | Chave do header `X-Admin-Key` para rotas administrativas |
| `Cors:AllowedOrigins` | Origens extras do front, separadas por vírgula |

No Render, use variáveis de ambiente com `__` no lugar de `:` (ex.: `MercadoPago__AccessToken`).

## Rotas administrativas

Exigem o header `X-Admin-Key`:
`GET /api/orders`, `GET /api/orders/{id}`, `PUT /api/orders/{id}/status`,
`POST/PUT/DELETE /api/products` e `POST/PUT/DELETE /api/categories`.

## Ambiente Mercado Pago

- Produção:
  - `MercadoPago:UseSandbox = false`
  - token de produção (`APP_USR-...`)
- Desenvolvimento/Teste:
  - `MercadoPago:UseSandbox = true`
  - token de teste (`TEST-...`)

## Segurança de configuração

Arquivos com segredos **não devem ser versionados**:
- `Olimpo.ProductAPI/appsettings.json`
- `Olimpo.ProductAPI/appsettings.Development.json`

Use variáveis de ambiente, `User Secrets` ou secrets do provedor de hospedagem.

## Comandos úteis

- Build:
  - `dotnet build APIOlimpo.sln`
- Testes:
  - `dotnet test APIOlimpo.sln`
- Rodar API:
  - `dotnet run --project Olimpo.ProductAPI/Olimpo.ProductAPI.csproj`

## Fluxo de checkout

1. Front envia `POST /api/orders` (itens com `productId`, `size`, `quantity`).
2. API valida, **reserva o estoque de forma atômica** (UPDATE condicional) e cria o pedido numa transação.
   Sem estoque: `409 Conflict`.
3. API cria a preferência no Mercado Pago, com validade igual à da reserva, e retorna `paymentUrl`.
4. Front redireciona o usuário para `paymentUrl`.
5. Mercado Pago chama `POST /api/webhooks/mercadopago`. A API consulta o pagamento na API do MP e:
   - `approved` → pedido `Pago` (troca atômica, idempotente), reserva confirmada e estoque baixado, e-mail enviado;
   - `rejected`/`cancelled` → só registra; a reserva continua para o cliente tentar de novo;
   - `refunded`/`charged_back` → pedido `Cancelado` e estoque devolvido (uma única vez).
6. `StockReservationCleanupService` (a cada 1 min) libera reservas vencidas e cancela pedidos pendentes.

> No plano gratuito do Render o serviço "dorme" após 15 min sem tráfego. Isso atrasa o webhook
> (o MP reenvia) e pausa a limpeza de reservas. Use `GET /health` num monitor externo ou um plano pago.

## Status do projeto

Projeto em fase final de integração com frontend e validação de deploy.

using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;

namespace Olimpo.ProductAPI.Filters
{
    /// <summary>
    /// Protege rotas administrativas (listar pedidos, mudar status, cadastrar produtos...).
    /// A requisição precisa do header "X-Admin-Key" igual a "Admin:ApiKey" da configuração.
    /// Se a chave não estiver configurada, a rota fica bloqueada (falha fechada).
    /// </summary>
    [AttributeUsage(AttributeTargets.Class | AttributeTargets.Method)]
    public class AdminApiKeyAttribute : Attribute, IAuthorizationFilter
    {
        public const string HeaderName = "X-Admin-Key";

        public void OnAuthorization(AuthorizationFilterContext context)
        {
            var configuration = context.HttpContext.RequestServices.GetRequiredService<IConfiguration>();
            var expected = configuration["Admin:ApiKey"];

            if (string.IsNullOrWhiteSpace(expected))
            {
                context.Result = new ObjectResult(new { message = "Rotas administrativas desabilitadas: configure Admin:ApiKey." })
                {
                    StatusCode = StatusCodes.Status503ServiceUnavailable
                };
                return;
            }

            if (!context.HttpContext.Request.Headers.TryGetValue(HeaderName, out var received) ||
                !FixedTimeEquals(received.ToString(), expected))
            {
                context.Result = new UnauthorizedResult();
            }
        }

        private static bool FixedTimeEquals(string a, string b)
        {
            var ha = SHA256.HashData(Encoding.UTF8.GetBytes(a));
            var hb = SHA256.HashData(Encoding.UTF8.GetBytes(b));
            return CryptographicOperations.FixedTimeEquals(ha, hb);
        }
    }
}

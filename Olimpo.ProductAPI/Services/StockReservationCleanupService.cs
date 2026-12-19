using Olimpo.ProductAPI.Model.Entities;
using Olimpo.ProductAPI.Repository;

namespace Olimpo.ProductAPI.Services
{
    public class StockReservationCleanupService : BackgroundService
    {
        private readonly IServiceProvider _serviceProvider;
        private readonly ILogger<StockReservationCleanupService> _logger;

        public StockReservationCleanupService(
            IServiceProvider serviceProvider,
            ILogger<StockReservationCleanupService> logger)
        {
            _serviceProvider = serviceProvider;
            _logger = logger;
        }

        protected override async Task ExecuteAsync(CancellationToken stoppingToken)
        {
            _logger.LogInformation("Stock Reservation Cleanup Service iniciado");

            while (!stoppingToken.IsCancellationRequested)
            {
                try
                {
                    await CleanupExpiredReservations();
                }
                catch (Exception ex)
                {
                    _logger.LogError($"Erro ao limpar reservas: {ex.Message}");
                }

                // Executar a cada 1 minuto
                await Task.Delay(TimeSpan.FromMinutes(1), stoppingToken);
            }
        }

        private async Task CleanupExpiredReservations()
        {
            using var scope = _serviceProvider.CreateScope();
            var reservationRepository = scope.ServiceProvider.GetRequiredService<IStockReservationRepository>();
            var orderRepository = scope.ServiceProvider.GetRequiredService<IOrderRepository>();

            var expiredReservations = (await reservationRepository.GetExpiredReservationsAsync()).ToList();
            var released = 0;

            foreach (var reservation in expiredReservations)
            {
                // Atômico: se o webhook confirmou essa reserva no mesmo instante, isto retorna false.
                if (!await reservationRepository.ReleaseReservationAsync(reservation.Id))
                    continue;

                released++;
                _logger.LogInformation("Reserva expirada liberada: Order {OrderId}, Product {ProductId}, Variant {VariantId}",
                    reservation.OrderId, reservation.ProductId, reservation.ProductVariantId);

                // Só cancela se ainda estiver Pendente (nunca sobrescreve um Pago que acabou de chegar).
                if (await orderRepository.TryUpdateStatusAsync(reservation.OrderId, OrderStatus.Cancelado, OrderStatus.Pendente))
                    _logger.LogInformation("Pedido {OrderId} cancelado por expiração", reservation.OrderId);
            }

            if (released > 0)
            {
                _logger.LogInformation("{Count} reservas expiradas liberadas", released);
            }
        }
    }
}

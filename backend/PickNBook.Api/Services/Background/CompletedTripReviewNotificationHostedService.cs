using System;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using PickNBook.Api.Services.Interfaces;

namespace PickNBook.Api.Services.Background
{
    public class CompletedTripReviewNotificationHostedService : BackgroundService
    {
        private static readonly TimeSpan InitialDelay = TimeSpan.FromSeconds(20);
        private static readonly TimeSpan PollInterval = TimeSpan.FromMinutes(10);

        private readonly IServiceProvider _serviceProvider;
        private readonly ILogger<CompletedTripReviewNotificationHostedService> _logger;

        public CompletedTripReviewNotificationHostedService(
            IServiceProvider serviceProvider,
            ILogger<CompletedTripReviewNotificationHostedService> logger)
        {
            _serviceProvider = serviceProvider;
            _logger = logger;
        }

        protected override async Task ExecuteAsync(CancellationToken stoppingToken)
        {
            _logger.LogInformation("Completed Trip Review Notification Hosted Service is starting.");

            try
            {
                await Task.Delay(InitialDelay, stoppingToken);
            }
            catch (OperationCanceledException)
            {
                return;
            }

            while (!stoppingToken.IsCancellationRequested)
            {
                try
                {
                    using var scope = _serviceProvider.CreateScope();
                    var reviewService = scope.ServiceProvider.GetRequiredService<ICompletedBookingReviewService>();
                    var count = await reviewService.DispatchCompletedTripReviewNotificationsAsync(DateTime.UtcNow, stoppingToken);
                    if (count > 0)
                    {
                        _logger.LogInformation("Dispatched {Count} completed-trip review prompt notification(s).", count);
                    }
                }
                catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
                {
                    break;
                }
                catch (Exception ex)
                {
                    _logger.LogError(ex, "Error occurred executing Completed Trip Review Notification Hosted Service.");
                }

                try
                {
                    await Task.Delay(PollInterval, stoppingToken);
                }
                catch (OperationCanceledException)
                {
                    break;
                }
            }

            _logger.LogInformation("Completed Trip Review Notification Hosted Service is stopping.");
        }
    }
}

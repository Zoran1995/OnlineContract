using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace OnlineContract.Services
{
    /// <summary>
    /// Runs long manual process executions (e.g. Draft Contract Purge) in the background, outside the HTTP request,
    /// so they finish even when the browser is closed. At most one run per process name at a time.
    /// </summary>
    public interface IBackgroundProcessRunner
    {
        /// <summary>
        /// Starts <paramref name="work"/> in its own DI scope. Returns false when a run with the same name is still active.
        /// </summary>
        bool TryStart(string processName, Func<IServiceProvider, CancellationToken, Task> work);

        /// <summary>
        /// The most recent run for the process (completed or not), or null if it was never started.
        /// </summary>
        Task? GetRun(string processName);
    }

    /// <summary>
    /// Also registered as a hosted service: on shutdown the runs are cancelled (ApplicationStopping) and the host waits
    /// (up to its shutdown timeout) until they have recorded their final status.
    /// </summary>
    public sealed class BackgroundProcessRunner : IBackgroundProcessRunner, IHostedService
    {
        private readonly IServiceScopeFactory _scopeFactory;
        private readonly IHostApplicationLifetime _lifetime;
        private readonly ILogger<BackgroundProcessRunner> _logger;
        private readonly Dictionary<string, Task> _runs = new(StringComparer.OrdinalIgnoreCase);
        private readonly object _gate = new();

        public BackgroundProcessRunner(IServiceScopeFactory scopeFactory, IHostApplicationLifetime lifetime, ILogger<BackgroundProcessRunner> logger)
        {
            _scopeFactory = scopeFactory;
            _lifetime = lifetime;
            _logger = logger;
        }

        public bool TryStart(string processName, Func<IServiceProvider, CancellationToken, Task> work)
        {
            lock (_gate)
            {
                if (_runs.TryGetValue(processName, out var existing) && !existing.IsCompleted)
                    return false;

                // Stops only when the application shuts down, not when the HTTP request ends.
                var stopping = _lifetime.ApplicationStopping;
                _runs[processName] = Task.Run(async () =>
                {
                    try
                    {
                        using var scope = _scopeFactory.CreateScope();
                        await work(scope.ServiceProvider, stopping);
                    }
                    catch (Exception ex)
                    {
                        _logger.LogError(ex, "Background run of '{ProcessName}' failed.", processName);
                    }
                });
                return true;
            }
        }

        public Task? GetRun(string processName)
        {
            lock (_gate)
            {
                return _runs.TryGetValue(processName, out var run) ? run : null;
            }
        }

        public Task StartAsync(CancellationToken cancellationToken) => Task.CompletedTask;

        public async Task StopAsync(CancellationToken cancellationToken)
        {
            Task[] active;
            lock (_gate)
            {
                active = _runs.Values.Where(t => !t.IsCompleted).ToArray();
            }
            if (active.Length == 0) return;

            try
            {
                await Task.WhenAll(active).WaitAsync(cancellationToken);
            }
            catch (OperationCanceledException)
            {
                _logger.LogWarning("Shutdown timeout reached while {Count} background process run(s) were still finishing.", active.Length);
            }
        }
    }
}

using Microsoft.Extensions.Logging;
using Microsoft.Maui.Networking;

namespace LLMClient.Services
{
    public class NetworkStatus
    {
        public bool IsConnected { get; set; }
        public bool IsWifi { get; set; }
        public bool IsMetered { get; set; }
        public string? ConnectionType { get; set; }
        public DateTime LastChecked { get; set; } = DateTime.UtcNow;
    }

    /// <summary>
    /// Service that monitors network connectivity and automatically handles download resumption
    /// </summary>
    public class NetworkAwareDownloadService : IDisposable
    {
        private readonly ILogger<NetworkAwareDownloadService> _logger;
        private readonly SmartDownloadManager _downloadManager;
        private readonly ILocalModelService _localModelService;
        private readonly ILocalizationService _localization;
        private readonly Timer _networkCheckTimer;
        
        private NetworkStatus _currentNetworkStatus = new();
        private bool _wasConnectedBefore = true;
        private DateTime? _lastDisconnectTime;
        private readonly Lock _resumeGuard = new();
        private volatile bool _disposed;
        private CancellationTokenSource? _autoResumeToken;
        
        private const int NETWORK_CHECK_INTERVAL_SECONDS = 30;
        private const int RECONNECT_GRACE_PERIOD_SECONDS = 30;
        private const int MAX_AUTO_RESUME_ATTEMPTS = 10;
        private int _autoResumeAttempts = 0;

        public event Action<NetworkStatus>? NetworkStatusChanged;
        public event Action<string>? NetworkMessageReceived;

        public NetworkAwareDownloadService(
            ILogger<NetworkAwareDownloadService> logger,
            SmartDownloadManager downloadManager,
            ILocalModelService localModelService,
            ILocalizationService localization)
        {
            _logger = logger;
            _downloadManager = downloadManager;
            _localModelService = localModelService;
            _localization = localization;

            Connectivity.Current.ConnectivityChanged += OnConnectivityChanged;
            _networkCheckTimer = new Timer(CheckNetworkHealth, null,
                TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(NETWORK_CHECK_INTERVAL_SECONDS));
            UpdateNetworkStatus();
        }

        private async void OnConnectivityChanged(object? sender, ConnectivityChangedEventArgs args)
        {
            if (_disposed) return;
            UpdateNetworkStatus();
            if (_currentNetworkStatus.IsConnected && !_wasConnectedBefore)
                await HandleNetworkReconnected();
            else if (!_currentNetworkStatus.IsConnected && _wasConnectedBefore)
                HandleNetworkDisconnected();
        }

        private async void CheckNetworkHealth(object? state)
        {
            try
            {
                if (_disposed) return;
                UpdateNetworkStatus();
                
                // Auto-resume logic
                if (_currentNetworkStatus.IsConnected && 
                    _localModelService.State == LocalModelState.NotDownloaded &&
                    _autoResumeAttempts < MAX_AUTO_RESUME_ATTEMPTS)
                {
                    var session = _downloadManager.GetCurrentSession();
                    if (!session.IsCompleted && session.FileProgress.Any())
                    {
                        await AttemptAutoResumeAsync();
                    }
                }
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error in network health check");
            }
        }

        private void UpdateNetworkStatus()
        {
            try
            {
                var oldStatus = _currentNetworkStatus;
                _currentNetworkStatus = ReadNetworkStatus();
                
                if (HasNetworkStatusChanged(oldStatus, _currentNetworkStatus))
                {
                    _logger.LogInformation($"Network status changed: Connected={_currentNetworkStatus.IsConnected}, " +
                        $"Type={_currentNetworkStatus.ConnectionType}, WiFi={_currentNetworkStatus.IsWifi}");
                        
                    NetworkStatusChanged?.Invoke(_currentNetworkStatus);
                    
                }
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error updating network status");
            }
        }

        private NetworkStatus ReadNetworkStatus()
        {
            var status = new NetworkStatus();
            try
            {
                var access = Connectivity.Current;
                var profiles = access.ConnectionProfiles.ToArray();
                status.IsConnected = access.NetworkAccess == NetworkAccess.Internet;
                status.IsWifi = profiles.Contains(ConnectionProfile.WiFi);
                status.ConnectionType = string.Join(", ", profiles);
                status.IsMetered = profiles.Contains(ConnectionProfile.Cellular) && !status.IsWifi;
#if ANDROID
                if (Android.App.Application.Context.GetSystemService(Android.Content.Context.ConnectivityService)
                    is Android.Net.ConnectivityManager manager)
                    status.IsMetered = manager.IsActiveNetworkMetered;
#endif
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Unable to read the current network state");
            }
            return status;
        }

        private static bool HasNetworkStatusChanged(NetworkStatus old, NetworkStatus current) =>
            old.IsConnected != current.IsConnected ||
            old.IsWifi != current.IsWifi ||
            old.IsMetered != current.IsMetered ||
            old.ConnectionType != current.ConnectionType;

        private void HandleNetworkDisconnected()
        {
            try
            {
                _wasConnectedBefore = false;
                _lastDisconnectTime = DateTime.UtcNow;
                
                _logger.LogWarning("Network disconnected");
                SendNetworkMessage("NetworkLost", "Utracono połączenie internetowe. Pobieranie zostanie wznowione po przywróceniu połączenia.");
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error handling network disconnection");
            }
        }

        private async Task HandleNetworkReconnected()
        {
            try
            {
                _wasConnectedBefore = true;
                var disconnectDuration = _lastDisconnectTime.HasValue 
                    ? DateTime.UtcNow - _lastDisconnectTime.Value
                    : TimeSpan.Zero;
                
                _logger.LogInformation($"Network reconnected after {disconnectDuration.TotalSeconds:F0} seconds");
                
                // Grace period before attempting auto-resume
                await Task.Delay(TimeSpan.FromSeconds(RECONNECT_GRACE_PERIOD_SECONDS));
                
                if (!_disposed && _currentNetworkStatus.IsConnected)
                {
                    SendNetworkMessage("NetworkRestored", "Połączenie internetowe przywrócone. Sprawdzanie przerwanych pobierań...");
                    await AttemptAutoResumeAsync();
                }
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error handling network reconnection");
            }
        }

        private async Task AttemptAutoResumeAsync()
        {
            CancellationTokenSource attempt;
            lock (_resumeGuard)
            {
                if (_disposed || _autoResumeToken is not null || _autoResumeAttempts >= MAX_AUTO_RESUME_ATTEMPTS)
                    return;
                _autoResumeToken = attempt = new CancellationTokenSource();
            }

            try
            {
                var session = _downloadManager.GetCurrentSession();
                if (session.IsCompleted || !session.FileProgress.Any()) return;

                Interlocked.Increment(ref _autoResumeAttempts);
                var queued = await _downloadManager.AutoResumeDownloadAsync();
                if (attempt.IsCancellationRequested) return;
                if (queued)
                    SendNetworkMessage("DownloadResuming", "Zlecono wznowienie pobierania.");
                else
                    SendNetworkMessage("AutoResumeFailed", "Nie udało się wznowić pobierania. Spróbuj ręcznie.");
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Automatic download resume failed");
            }
            finally
            {
                lock (_resumeGuard)
                {
                    _autoResumeToken = null;
                    attempt.Dispose();
                }
            }
        }

        private void SendNetworkMessage(string messageKey, string fallbackMessage)
        {
            try
            {
                // Try to get localized message
                var localizedMessage = _localization?.GetString(messageKey) ?? fallbackMessage;
                NetworkMessageReceived?.Invoke(localizedMessage);
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, $"Error sending network message: {messageKey}");
                NetworkMessageReceived?.Invoke(fallbackMessage);
            }
        }

        public NetworkStatus GetCurrentNetworkStatus() => _currentNetworkStatus;

        public bool ShouldAllowDownload()
        {
            if (!_currentNetworkStatus.IsConnected)
                return false;

            // If connection is metered, ask user (this would be handled by UI)
            if (_currentNetworkStatus.IsMetered)
            {
                _logger.LogWarning("Connection is metered - download should require user confirmation");
                // Return true for now, but UI should show warning
            }

            return true;
        }

        public void CancelAutoResume()
        {
            lock (_resumeGuard) _autoResumeToken?.Cancel();
            Interlocked.Exchange(ref _autoResumeAttempts, 0);
            _logger.LogInformation("Auto-resume cancelled by user");
        }

        public void ResetAutoResumeCounter()
        {
            Interlocked.Exchange(ref _autoResumeAttempts, 0);
            _logger.LogInformation("Auto-resume counter reset");
        }

        public void Dispose()
        {
            try
            {
                lock (_resumeGuard)
                {
                    if (_disposed) return;
                    _disposed = true;
                    _autoResumeToken?.Cancel();
                }
                Connectivity.Current.ConnectivityChanged -= OnConnectivityChanged;
                _networkCheckTimer.Dispose();
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error disposing NetworkAwareDownloadService");
            }
        }
    }
}
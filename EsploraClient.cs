using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Serialization;

namespace BitKeyWalletReader;

public sealed record ChainStats(
    [property: JsonPropertyName("funded_txo_sum")] long FundedTxoSum,
    [property: JsonPropertyName("spent_txo_sum")] long SpentTxoSum,
    [property: JsonPropertyName("tx_count")] int TxCount);

public sealed record AddressStats(
    [property: JsonPropertyName("chain_stats")] ChainStats ChainStats,
    [property: JsonPropertyName("mempool_stats")] ChainStats MempoolStats);

/// <summary>A deliberately small client for the public Esplora address endpoint.</summary>
public sealed class EsploraClient : IDisposable
{
    readonly HttpClient _http;
    readonly string[] _apiBases;
    DateTime _lastCall = DateTime.MinValue;
    int _activeApi;

    public EsploraClient(string apiBase)
    {
        var primary = apiBase.TrimEnd('/');
        _apiBases = primary.Equals("https://mempool.space/api", StringComparison.OrdinalIgnoreCase)
            ? [primary, "https://blockstream.info/api"]
            : [primary];
        _http = new HttpClient { Timeout = TimeSpan.FromSeconds(20) };
        _http.DefaultRequestHeaders.UserAgent.ParseAdd("BitKeyWalletReader/1.0");
    }

    public int CallCount { get; private set; }

    public async Task<AddressStats> GetAddress(string address, CancellationToken cancellationToken)
    {
        // Keep requests sequential and lightly paced when using a shared public explorer.
        var delay = _lastCall.AddMilliseconds(250) - DateTime.UtcNow;
        if (delay > TimeSpan.Zero)
            await Task.Delay(delay, cancellationToken);

        Exception? lastError = null;
        var attemptsPerApi = _apiBases.Length == 1 ? 3 : 2;
        for (var apiOffset = 0; apiOffset < _apiBases.Length; apiOffset++)
        {
            var apiIndex = (_activeApi + apiOffset) % _apiBases.Length;
            var apiBase = _apiBases[apiIndex];
            for (var attempt = 1; attempt <= attemptsPerApi; attempt++)
            {
                try
                {
                    CallCount++;
                    _lastCall = DateTime.UtcNow;
                    using var response = await _http.GetAsync(
                        $"{apiBase}/address/{Uri.EscapeDataString(address)}", cancellationToken);
                    if (response.StatusCode == HttpStatusCode.TooManyRequests)
                        throw new HttpRequestException($"{apiBase} returned HTTP 429 (rate limited).");

                    response.EnsureSuccessStatusCode();
                    var result = await response.Content.ReadFromJsonAsync<AddressStats>(cancellationToken);
                    _activeApi = apiIndex;
                    return result ?? throw new HttpRequestException($"{apiBase} returned an empty response.");
                }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                {
                    throw;
                }
                catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
                {
                    lastError = ex;
                    if (attempt < attemptsPerApi)
                        await Task.Delay(TimeSpan.FromSeconds(attempt), cancellationToken);
                }
            }
        }

        throw new HttpRequestException(
            $"All Esplora endpoints failed while querying {address}: {lastError?.Message}",
            lastError);
    }

    public void Dispose() => _http.Dispose();
}

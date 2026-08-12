namespace BitKeyWalletReader;

public sealed record AddressScan(
    int Index,
    string Address,
    bool Used,
    long ConfirmedBalanceSat,
    long MempoolDeltaSat);

public sealed record ChainScanResult(
    int AddressesScanned,
    int UsedAddresses,
    int TrailingUnused,
    long ConfirmedBalanceSat,
    long MempoolDeltaSat,
    bool DiscoveryComplete);

public sealed class WalletScanner(EsploraClient esplora)
{
    public async Task<ChainScanResult> ScanChain(
        DescriptorWallet descriptor,
        int gapLimit,
        int maxAddresses,
        Action<AddressScan>? addressScanned,
        CancellationToken cancellationToken)
    {
        var trailingUnused = 0;
        var usedAddresses = 0;
        long confirmedBalanceSat = 0;
        long mempoolDeltaSat = 0;
        var scanned = 0;

        for (var index = 0; index < maxAddresses && trailingUnused < gapLimit; index++)
        {
            var address = descriptor.DeriveAddress((uint)index).ToString();
            var stats = await esplora.GetAddress(address, cancellationToken);
            var used = stats.ChainStats.TxCount > 0 || stats.MempoolStats.TxCount > 0;
            var confirmed = stats.ChainStats.FundedTxoSum - stats.ChainStats.SpentTxoSum;
            var mempoolDelta = stats.MempoolStats.FundedTxoSum - stats.MempoolStats.SpentTxoSum;

            scanned++;
            confirmedBalanceSat += confirmed;
            mempoolDeltaSat += mempoolDelta;
            if (used)
            {
                usedAddresses++;
                trailingUnused = 0;
            }
            else
            {
                trailingUnused++;
            }

            addressScanned?.Invoke(new AddressScan(index, address, used, confirmed, mempoolDelta));
        }

        return new ChainScanResult(
            scanned,
            usedAddresses,
            trailingUnused,
            confirmedBalanceSat,
            mempoolDeltaSat,
            trailingUnused >= gapLimit);
    }
}

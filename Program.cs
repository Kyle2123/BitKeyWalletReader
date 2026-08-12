using System.Globalization;

namespace BitKeyWalletReader;

internal static class Program
{
    public static async Task<int> Main(string[] args)
    {
        try
        {
            if (args.Length == 0 || args[0] is "-h" or "--help" or "help")
            {
                PrintUsage();
                return args.Length == 0 ? 1 : 0;
            }

            if (args[0] == "selftest")
                return SelfTest.Run() ? 0 : 1;

            if (args[0] is not ("scan" or "derive"))
                throw new ArgumentException($"Unknown command '{args[0]}'. Expected scan, derive, or selftest.");
            if (args.Length < 2)
                throw new ArgumentException($"The {args[0]} command requires an export filename, or '-' to read stdin.");

            var command = args[0];
            var input = args[1];
            var options = CliOptions.Parse(args[2..]);
            var exportText = input == "-"
                ? await Console.In.ReadToEndAsync()
                : await File.ReadAllTextAsync(input);

            var bundle = DescriptorWallet.ParseBundle(exportText);
            Console.WriteLine($"Parsed {bundle.External.Threshold}-of-{bundle.External.KeyCount} P2WSH sorted-multisig descriptor.");
            Console.WriteLine("External = receive chain; internal = change chain.\n");

            if (command == "derive")
            {
                PrintDerived(bundle, options.Count);
                return 0;
            }

            using var cancellation = new CancellationTokenSource();
            Console.CancelKeyPress += (_, e) =>
            {
                e.Cancel = true;
                cancellation.Cancel();
            };

            var client = new EsploraClient(options.ApiBase);
            var scanner = new WalletScanner(client);
            Console.WriteLine($"Scanning with gap limit {options.GapLimit} (Ctrl+C to stop)...\n");

            var external = await ScanAndPrint(
                scanner, "external", bundle.External, options, cancellation.Token);
            var internalResult = await ScanAndPrint(
                scanner, "internal", bundle.Internal, options, cancellation.Token);

            var confirmedSat = external.ConfirmedBalanceSat + internalResult.ConfirmedBalanceSat;
            var mempoolDeltaSat = external.MempoolDeltaSat + internalResult.MempoolDeltaSat;

            Console.WriteLine("Wallet total");
            Console.WriteLine($"  Confirmed:          {FormatBtc(confirmedSat)} BTC ({confirmedSat:N0} sat)");
            Console.WriteLine($"  Mempool delta:      {FormatSignedBtc(mempoolDeltaSat)} BTC ({mempoolDeltaSat:+#,0;-#,0;0} sat)");
            Console.WriteLine($"  Including mempool:  {FormatBtc(confirmedSat + mempoolDeltaSat)} BTC");
            Console.WriteLine($"  Esplora HTTP calls: {client.CallCount}");

            if (!external.DiscoveryComplete || !internalResult.DiscoveryComplete)
            {
                Console.Error.WriteLine(
                    "\nWARNING: discovery hit --max-addresses before finding a full unused gap. " +
                    "The reported balance may be incomplete; rerun with a larger limit.");
                return 2;
            }

            return 0;
        }
        catch (OperationCanceledException)
        {
            Console.Error.WriteLine("Scan cancelled.");
            return 130;
        }
        catch (Exception ex) when (ex is ArgumentException or FormatException or IOException or HttpRequestException)
        {
            Console.Error.WriteLine($"Error: {ex.Message}");
            return 1;
        }
    }

    static async Task<ChainScanResult> ScanAndPrint(
        WalletScanner scanner,
        string chainName,
        DescriptorWallet descriptor,
        CliOptions options,
        CancellationToken cancellationToken)
    {
        Console.WriteLine($"{chainName} chain");
        var result = await scanner.ScanChain(
            descriptor,
            options.GapLimit,
            options.MaxAddresses,
            address =>
            {
                if (options.ShowAll || address.Used)
                {
                    var state = address.Used ? "used" : "unused";
                    Console.WriteLine(
                        $"  {chainName}/{address.Index,-4} {address.Address}  {state,-6}  " +
                        $"confirmed={FormatBtc(address.ConfirmedBalanceSat)} BTC  " +
                        $"mempool={FormatSignedBtc(address.MempoolDeltaSat)} BTC");
                }
            },
            cancellationToken);

        Console.WriteLine(
            $"  Scanned {result.AddressesScanned} address(es); " +
            $"{result.UsedAddresses} used; confirmed {FormatBtc(result.ConfirmedBalanceSat)} BTC; " +
            $"stopped after {result.TrailingUnused} consecutive unused.\n");
        return result;
    }

    static void PrintDerived(DescriptorBundle bundle, int count)
    {
        for (var i = 0u; i < count; i++)
            Console.WriteLine($"external/{i}\t{bundle.External.DeriveAddress(i)}");
        for (var i = 0u; i < count; i++)
            Console.WriteLine($"internal/{i}\t{bundle.Internal.DeriveAddress(i)}");
    }

    static string FormatBtc(long satoshis) =>
        (satoshis / 100_000_000m).ToString("0.00000000", CultureInfo.InvariantCulture);

    static string FormatSignedBtc(long satoshis)
    {
        var btc = satoshis / 100_000_000m;
        return btc.ToString("+0.00000000;-0.00000000;0.00000000", CultureInfo.InvariantCulture);
    }

    static void PrintUsage()
    {
        Console.WriteLine("""
            BitKeyWalletReader - derive and scan a Bitkey 2-of-3 descriptor export

            Usage:
              dotnet run -- scan <export-file|-> [options]
              dotnet run -- derive <export-file|-> [--count N]
              dotnet run -- selftest

            scan options:
              --gap-limit N       Consecutive unused addresses that end discovery (default: 20)
              --max-addresses N   Safety limit per chain (default: 1000)
              --api-base URL      Esplora API root (default: https://mempool.space/api)
              --show-all          Print unused as well as used addresses

            derive options:
              --count N           Addresses to print from each chain (default: 5)

            Use '-' to pipe the export through stdin instead of naming a file.
            """);
    }
}

internal sealed record CliOptions(
    int GapLimit,
    int MaxAddresses,
    int Count,
    string ApiBase,
    bool ShowAll)
{
    public static CliOptions Parse(string[] args)
    {
        var gapLimit = 20;
        var maxAddresses = 1_000;
        var count = 5;
        var apiBase = "https://mempool.space/api";
        var showAll = false;

        for (var i = 0; i < args.Length; i++)
        {
            switch (args[i])
            {
                case "--gap-limit":
                    gapLimit = ReadPositiveInt(args, ref i, "--gap-limit");
                    break;
                case "--max-addresses":
                    maxAddresses = ReadPositiveInt(args, ref i, "--max-addresses");
                    break;
                case "--count":
                    count = ReadPositiveInt(args, ref i, "--count");
                    break;
                case "--api-base":
                    apiBase = ReadValue(args, ref i, "--api-base").TrimEnd('/');
                    if (!Uri.TryCreate(apiBase, UriKind.Absolute, out var uri) || uri.Scheme is not ("http" or "https"))
                        throw new ArgumentException("--api-base must be an absolute HTTP(S) URL.");
                    break;
                case "--show-all":
                    showAll = true;
                    break;
                default:
                    throw new ArgumentException($"Unknown option '{args[i]}'.");
            }
        }

        if (maxAddresses < gapLimit)
            throw new ArgumentException("--max-addresses must be at least as large as --gap-limit.");
        return new CliOptions(gapLimit, maxAddresses, count, apiBase, showAll);
    }

    static int ReadPositiveInt(string[] args, ref int index, string option)
    {
        var raw = ReadValue(args, ref index, option);
        if (!int.TryParse(raw, out var value) || value <= 0)
            throw new ArgumentException($"{option} must be a positive integer.");
        return value;
    }

    static string ReadValue(string[] args, ref int index, string option)
    {
        if (++index >= args.Length)
            throw new ArgumentException($"{option} requires a value.");
        return args[index];
    }
}

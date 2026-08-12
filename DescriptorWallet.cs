using System.Text.RegularExpressions;
using NBitcoin;
using NBitcoin.DataEncoders;

namespace BitKeyWalletReader;

/// <summary>
/// Parses a wsh(sortedmulti(...)) output descriptor and derives its native-SegWit
/// P2WSH addresses. No private key material is required or accepted.
/// </summary>
public sealed class DescriptorWallet
{
    readonly List<(ExtPubKey Xpub, uint[] FixedPath)> _keys;

    DescriptorWallet(int threshold, List<(ExtPubKey, uint[])> keys)
    {
        Threshold = threshold;
        _keys = keys;
    }

    public int Threshold { get; }
    public int KeyCount => _keys.Count;

    public BitcoinAddress DeriveAddress(uint index) =>
        DeriveWitnessScript(index).WitHash.GetAddress(Network.Main);

    public Script DeriveWitnessScript(uint index)
    {
        var childPublicKeys = _keys
            .Select(key =>
            {
                var child = key.Xpub;
                foreach (var step in key.FixedPath)
                    child = child.Derive(step);
                return child.Derive(index).PubKey;
            })
            // sortedmulti means BIP67 bytewise lexicographic ordering at every index.
            .OrderBy(publicKey => publicKey.ToHex(), StringComparer.Ordinal)
            .ToArray();

        return PayToMultiSigTemplate.Instance.GenerateScriptPubKey(Threshold, childPublicKeys);
    }

    internal static DescriptorWallet Parse(string descriptor)
    {
        descriptor = StripLabel(descriptor);
        ValidateChecksum(descriptor);
        var body = StripChecksum(descriptor);

        var match = Regex.Match(body, @"^wsh\(sortedmulti\((\d+),(.+)\)\)$");
        if (!match.Success)
            throw new FormatException("Only wsh(sortedmulti(...)) descriptors are supported.");

        var threshold = int.Parse(match.Groups[1].Value);
        var keys = new List<(ExtPubKey, uint[])>();
        foreach (var expression in match.Groups[2].Value.Split(','))
        {
            // Origin metadata is informational here. Every step after the exported xpub
            // must be public/non-hardened, and the final component must be a wildcard.
            var keyMatch = Regex.Match(
                expression.Trim(),
                @"^(?:\[[0-9a-fA-F]{8}(?:/\d+['hH]?)*\])?([A-Za-z0-9]+?)((?:/\d+)*)/\*$");
            if (!keyMatch.Success)
                throw new FormatException($"Unparseable descriptor key expression: {expression.Trim()}");

            var encodedXpub = NormalizeExtendedPublicKey(keyMatch.Groups[1].Value);
            var fixedPath = keyMatch.Groups[2].Value
                .Split('/', StringSplitOptions.RemoveEmptyEntries)
                .Select(uint.Parse)
                .ToArray();
            var xpub = new BitcoinExtPubKey(encodedXpub, Network.Main).ExtPubKey;
            keys.Add((xpub, fixedPath));
        }

        if (threshold < 1 || threshold > keys.Count)
            throw new FormatException($"Invalid multisig threshold {threshold} for {keys.Count} keys.");
        if (keys.Count < 2)
            throw new FormatException("A multisig descriptor must contain at least two keys.");

        return new DescriptorWallet(threshold, keys);
    }

    internal static string Checksum(string descriptorBody)
    {
        const string inputCharset = "0123456789()[],'/*abcdefgh@:$%{}IJKLMNOPQRSTUVWXYZ&+-.;<=>?!^_|~ijklmnopqrstuvwxyzABCDEFGH`#\"\\ ";
        const string checksumCharset = "qpzry9x8gf2tvdw0s3jn54khce6mua7l";
        ulong[] generator = [0xf5dee51989UL, 0xa9fdca3312UL, 0x1bab10e32dUL, 0x3706b1677aUL, 0x644d626ffdUL];

        var symbols = new List<int>();
        var groups = new List<int>();
        foreach (var character in descriptorBody)
        {
            var value = inputCharset.IndexOf(character);
            if (value < 0)
                throw new FormatException($"Character not allowed in an output descriptor: '{character}'.");
            symbols.Add(value & 31);
            groups.Add(value >> 5);
            if (groups.Count == 3)
            {
                symbols.Add(groups[0] * 9 + groups[1] * 3 + groups[2]);
                groups.Clear();
            }
        }

        if (groups.Count == 1) symbols.Add(groups[0]);
        if (groups.Count == 2) symbols.Add(groups[0] * 3 + groups[1]);

        ulong checksum = 1;
        foreach (var value in symbols)
            checksum = PolymodStep(checksum, (ulong)value, generator);
        for (var i = 0; i < 8; i++)
            checksum = PolymodStep(checksum, 0, generator);
        checksum ^= 1;

        var result = new char[8];
        for (var i = 0; i < result.Length; i++)
            result[i] = checksumCharset[(int)((checksum >> (5 * (7 - i))) & 31)];
        return new string(result);
    }

    static ulong PolymodStep(ulong checksum, ulong value, ulong[] generator)
    {
        var top = checksum >> 35;
        checksum = ((checksum & 0x7ffffffffUL) << 5) ^ value;
        for (var i = 0; i < generator.Length; i++)
            if (((top >> i) & 1) != 0)
                checksum ^= generator[i];
        return checksum;
    }

    static string NormalizeExtendedPublicKey(string key)
    {
        if (key.StartsWith("xpub", StringComparison.Ordinal))
            return key;
        if (key.Length < 4 || key[..4] is not ("ypub" or "zpub" or "Ypub" or "Zpub"))
            throw new FormatException($"Unsupported extended public key prefix in '{key[..Math.Min(4, key.Length)]}'.");

        var payload = Encoders.Base58Check.DecodeData(key);
        // Normalize SLIP-132 mainnet public version bytes to BIP32 xpub.
        payload[0] = 0x04;
        payload[1] = 0x88;
        payload[2] = 0xB2;
        payload[3] = 0x1E;
        return Encoders.Base58Check.EncodeData(payload);
    }

    static void ValidateChecksum(string descriptor)
    {
        var separator = descriptor.IndexOf('#');
        if (separator < 0)
            return;

        var actual = descriptor[(separator + 1)..];
        var expected = Checksum(descriptor[..separator]);
        if (actual != expected)
            throw new FormatException(
                $"Descriptor checksum mismatch: export has #{actual}, calculated #{expected}.");
    }

    static string StripChecksum(string descriptor)
    {
        var separator = descriptor.IndexOf('#');
        return separator < 0 ? descriptor : descriptor[..separator];
    }

    static string StripLabel(string line) =>
        Regex.Replace(line.Trim(), @"^[A-Za-z]+\s*:\s*", "");

    public static DescriptorBundle ParseBundle(string exportText)
    {
        var lines = exportText
            .Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(StripLabel)
            .Where(line => line.Length > 0)
            .ToList();

        if (lines.Count == 0)
            throw new FormatException("The export did not contain a descriptor.");

        if (lines.Count == 1 && lines[0].Contains('<'))
        {
            ValidateChecksum(lines[0]);
            var multipathBody = StripChecksum(lines[0]);
            var external = Regex.Replace(multipathBody, @"<(\d+);\d+>", "$1");
            var internalDescriptor = Regex.Replace(multipathBody, @"<\d+;(\d+)>", "$1");
            return new DescriptorBundle(Parse(external), Parse(internalDescriptor));
        }

        if (lines.Count != 2)
            throw new FormatException(
                "Expected two descriptor lines (external and internal), or one <0;1> multipath descriptor.");

        var first = Parse(lines[0]);
        var second = Parse(lines[1]);
        if (first.Threshold != second.Threshold || first.KeyCount != second.KeyCount)
            throw new FormatException("External and internal descriptors have different multisig policies.");
        return new DescriptorBundle(first, second);
    }
}

public sealed record DescriptorBundle(DescriptorWallet External, DescriptorWallet Internal);

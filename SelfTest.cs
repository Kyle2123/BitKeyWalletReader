namespace BitKeyWalletReader;

internal static class SelfTest
{
    public static bool Run()
    {
        var passed = true;
        Check("BIP380 checksum", DescriptorWallet.Checksum("raw(deadbeef)"), "89f8spxm");

        // Bitcoin Core descriptor_tests.cpp RANGE vector. Exact witness scripts prove
        // BIP32 child derivation and BIP67 sorting independently of address encoding.
        var descriptor = DescriptorWallet.Parse(
            "wsh(sortedmulti(2," +
            "xpub6ERApfZwUNrhLCkDtcHTcxd75RbzS1ed54G1LkBUHQVHQKqhMkhgbmJbZRkrgZw4koxb5JaHWkY4ALHY2grBGRjaDMzQLcgJvLJuZZvRcEL/*," +
            "xpub68NZiKmJWnxxS6aaHmn81bvJeTESw724CRDs6HbuccFQN9Ku14VQrADWgqbhhTHBaohPX4CjNLf9fq9MYo6oDaPPLPxSb7gwQN3ih19Zm4Y/0/0/*))");

        string[] expectedScripts =
        [
            "5221025d5fc65ebb8d44a5274b53bac21ff8307fec2334a32df05553459f8b1f7fe1b62102fbd47cc8034098f0e6a94c6aeee8528abf0a2153a5d8e46d325b7284c046784652ae",
            "52210264fd4d1f5dea8ded94c61e9641309349b62f27fbffe807291f664e286bfbe6472103f4ece6dfccfa37b211eb3d0af4d0c61dba9ef698622dc17eecdf764beeb005a652ae",
            "5221022ccabda84c30bad578b13c89eb3b9544ce149787e5b538175b1d1ba259cbb83321024d902e1a2fc7a8755ab5b694c575fce742c48d9ff192e63df5193e4c7afe1f9c52ae"
        ];

        for (var i = 0; i < expectedScripts.Length; i++)
            Check($"sortedmulti script index {i}", descriptor.DeriveWitnessScript((uint)i).ToHex(), expectedScripts[i]);

        var multipath = DescriptorWallet.ParseBundle(
            "wsh(sortedmulti(2," +
            "xpub6ERApfZwUNrhLCkDtcHTcxd75RbzS1ed54G1LkBUHQVHQKqhMkhgbmJbZRkrgZw4koxb5JaHWkY4ALHY2grBGRjaDMzQLcgJvLJuZZvRcEL/<0;1>/*," +
            "xpub68NZiKmJWnxxS6aaHmn81bvJeTESw724CRDs6HbuccFQN9Ku14VQrADWgqbhhTHBaohPX4CjNLf9fq9MYo6oDaPPLPxSb7gwQN3ih19Zm4Y/0/0/<0;1>/*))");
        CheckTrue(
            "multipath receive/change expansion",
            multipath.External.DeriveAddress(0) != multipath.Internal.DeriveAddress(0));

        var rejectedBadChecksum = false;
        try
        {
            DescriptorWallet.Parse("wsh(sortedmulti(2,bad))#aaaaaaaa");
        }
        catch (FormatException)
        {
            rejectedBadChecksum = true;
        }
        CheckTrue("bad descriptor checksum rejected", rejectedBadChecksum);

        Console.WriteLine(passed ? "Self-test passed." : "SELF-TEST FAILED.");
        return passed;

        void Check(string name, string actual, string expected)
        {
            var success = actual == expected;
            passed &= success;
            Console.WriteLine($"{(success ? "PASS" : "FAIL")}  {name}");
            if (!success)
                Console.WriteLine($"      actual:   {actual}\n      expected: {expected}");
        }

        void CheckTrue(string name, bool success)
        {
            passed &= success;
            Console.WriteLine($"{(success ? "PASS" : "FAIL")}  {name}");
        }
    }
}

# BitKeyWalletReader

A minimal, watch-only proof of concept for reading the balance of a Bitkey 2-of-3
Bitcoin wallet from its **Current wallet descriptor (XPUB bundle)** export.

The application derives the wallet's P2WSH addresses locally and queries the public
[mempool.space Esplora API](https://github.com/Blockstream/esplora/blob/master/API.md)
for their on-chain balances, with automatic failover to Blockstream's compatible public
API. It does not use CoinStats and never needs private keys.

## Why three xpub balance calls do not work

Bitkey funds are not held by three independent single-key HD wallets. The export is an
output descriptor similar to:

```text
External: wsh(sortedmulti(2,[origin]xpubA/0/*,[origin]xpubB/0/*,[origin]xpubC/0/*))#checksum
Internal: wsh(sortedmulti(2,[origin]xpubA/1/*,[origin]xpubB/1/*,[origin]xpubC/1/*))#checksum
```

For address index `i`, the reader must:

1. Derive child `i` from **each** of the three extended public keys on the receive
   (`/0`) or change (`/1`) path.
2. Sort the three compressed child public keys lexicographically
   ([BIP67](https://github.com/bitcoin/bips/blob/master/bip-0067.mediawiki)).
3. Build the 2-of-3 multisig witness script.
4. SHA-256-hash that complete script and encode the result as a native-SegWit P2WSH
   (`bc1q...`) address.

The blockchain outputs belong to that combined script hash. They do not belong to an
address derived from `xpubA`, `xpubB`, or `xpubC` alone, so calling an API's ordinary
single-xpub balance resolver three times and adding its answers will normally return
zero or unrelated single-signature balances. A wallet API must accept the complete
descriptor (threshold, script wrapper, all keys, derivation paths, and `sortedmulti`
semantics), or the caller must derive the resulting addresses first.

Bitcoin Core's [descriptor documentation](https://github.com/bitcoin/bitcoin/blob/master/doc/descriptors.md)
shows the same lockstep derivation rule: wildcard index `i` is applied to every key,
then `sortedmulti` determines the public-key order in the resulting witness script.

## What wallet-API support requires

CoinStats' public documentation describes its Bitcoin xpub endpoint as tracking the
addresses derived from one extended public key. Supporting Bitkey completely requires a
descriptor-aware variant of that resolver:

1. Accept the complete `wsh(sortedmulti(2,...))` descriptor, not three unrelated xpub
   requests.
2. Validate the descriptor checksum and expand receive/change (`/0` and `/1`) paths.
3. Derive all cosigner child keys in lockstep and build each P2WSH script/address.
4. Discover used addresses on both chains with a gap limit, then aggregate their UTXOs or
   funded/spent totals.

Alternatively, a client can do steps 1-3 and call CoinStats once per derived `bc1q...`
address, but that loses the main scaling and credit-cost benefit of xpub support.

## Requirements

- [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0)
- Internet access to `https://mempool.space/api`, or another Esplora-compatible server

The only NuGet dependency is [NBitcoin](https://github.com/MetacoSA/NBitcoin), used for
BIP32 public derivation and Bitcoin script/address construction.

## Run

In the Bitkey app, export **Settings → Exports → Current wallet descriptor (XPUB
bundle)** and save it outside this repository, for example as `/tmp/bitkey-export.txt`.

```bash
dotnet restore
dotnet run -- selftest
dotnet run -- derive /tmp/bitkey-export.txt --count 5
dotnet run -- scan /tmp/bitkey-export.txt
```

You can avoid saving the export by supplying it on standard input:

```bash
pbpaste | dotnet run -- scan - 00
```

Useful scan options:

```text
--gap-limit N       consecutive unused addresses that end discovery (default 20)
--max-addresses N   safety cap per receive/change chain (default 1000)
--api-base URL      use a private or alternative Esplora server (disables public failover)
--show-all          print unused as well as used addresses
```

The scan reports:

- confirmed balance (`chain_stats.funded_txo_sum - spent_txo_sum`);
- net unconfirmed change from `mempool_stats`; and
- the total including mempool activity.

Both the external/receive and internal/change chains are scanned. Discovery continues
until it finds 20 consecutive unused addresses on each chain, the conventional BIP87
multisig [gap limit](https://github.com/bitcoin/bips/blob/master/bip-0087.mediawiki#address-discovery).
If your wallet can intentionally leave a larger unused gap, increase
`--gap-limit`.

## Supported input

- Bitkey's two-line `External:` / `Internal:` export
- A single Bitcoin multipath descriptor using `<0;1>`
- `wsh(sortedmulti(...))` with optional BIP32 origin metadata and descriptor checksum
- Mainnet `xpub`, `ypub`, `zpub`, `Ypub`, or `Zpub` public keys

This proof of concept is mainnet-only and intentionally supports Bitkey-style P2WSH
sorted multisig rather than every output-descriptor expression.

## Verification and limitations

`dotnet run -- selftest` checks the descriptor checksum implementation and exact BIP32 +
BIP67 witness scripts against published Bitcoin Core test vectors.

This is demonstration code, not a production indexer. A public explorer learns the
derived addresses being queried and can associate requests by IP and timing. For better
privacy and reliability, point `--api-base` at your own Esplora instance or import the
complete descriptor into a private Bitcoin Core watch-only descriptor wallet.

The export contains no private keys and cannot spend funds, but it reveals every past and
future address in the wallet. Treat it as sensitive financial information and never
commit a real export to GitHub.

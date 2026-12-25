# Rust core (experimental)

Not used by the app yet. Why it exists, what was measured and what has to be true before the app calls it:
[docs/adr/0001-rust-core.md](../docs/adr/0001-rust-core.md).

| Crate | What it does |
|---|---|
| `phobia-vault` | Opens the wallet's vault file (formats 2 and 3) |

```bash
cargo test --release     # parity with vault files the C# wallet wrote (core/fixtures)
cargo bench              # key derivation and vault opening
```

The fixtures hold public test phrases under public passwords. Never put a real vault there.

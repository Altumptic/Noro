#!/usr/bin/env python3
"""Cost of one offline password guess against a stolen wallet file, per wallet.

An attacker who copies the encrypted wallet file tries passwords offline. What slows them is the key
derivation the wallet runs on every password. This script runs each wallet's own derivation, with the
parameters its published source uses, on this machine, and prints the time and memory one guess costs.

Parameters and where they come from (read from each project's source on the date in docs/COMPARISON.md):
  Noro      Argon2id, 128 MiB, 3 passes, 2 lanes desktop/src/Umbrella.Wallet.Infrastructure/EncryptedFileSeedVault.cs
  Sparrow   Argon2id, 256 MiB, 10 passes, 4 lanes drongo Argon2KeyDeriver.SPRW1_PARAMETERS
  MetaMask  PBKDF2-HMAC-SHA256, 900,000 rounds   @metamask/browser-passworder DEFAULT_DERIVATION_PARAMS
  Electrum  PBKDF2-HMAC-SHA512, 1,024 rounds     electrum/storage.py get_eckey_from_password

Requires: Python 3.9+, argon2-cffi (pip install argon2-cffi). Usage: python3 scripts/bench-vault-kdf.py [runs]
"""
import hashlib
import os
import platform
import statistics
import sys
import time

from argon2.low_level import Type, hash_secret_raw

PASSWORD = b"correct horse battery staple"
SALT = os.urandom(16)


def argon2id(memory_kib: int, passes: int, lanes: int):
    return lambda: hash_secret_raw(PASSWORD, SALT, time_cost=passes, memory_cost=memory_kib,
                                   parallelism=lanes, hash_len=32, type=Type.ID)


def pbkdf2(digest: str, rounds: int, salt: bytes):
    return lambda: hashlib.pbkdf2_hmac(digest, PASSWORD, salt, rounds)


WALLETS = [
    ("Noro 4.10", "Argon2id m=128 MiB t=3 p=2", 128, argon2id(128 * 1024, 3, 2)),
    ("Noro before 4.10", "Argon2id m=64 MiB t=4 p=2", 64, argon2id(64 * 1024, 4, 2)),
    ("Sparrow", "Argon2id m=256 MiB t=10 p=4", 256, argon2id(256 * 1024, 10, 4)),
    ("MetaMask (browser-passworder default)", "PBKDF2-SHA256 900,000", 0, pbkdf2("sha256", 900_000, SALT * 2)),
    ("Electrum", "PBKDF2-SHA512 1,024, empty salt", 0, pbkdf2("sha512", 1024, b"")),
]


def main() -> None:
    runs = int(sys.argv[1]) if len(sys.argv) > 1 else 5
    print(f"# {platform.processor() or platform.machine()} · {os.cpu_count()} logical CPUs · "
          f"Python {platform.python_version()} · median of {runs} runs")
    print("| Wallet | Derivation | Memory per guess | Time per guess | Guesses per second (this machine) |")
    print("|---|---|---:|---:|---:|")
    for name, desc, mib, fn in WALLETS:
        fn()  # warm-up
        times = []
        for _ in range(runs):
            start = time.perf_counter()
            fn()
            times.append(time.perf_counter() - start)
        t = statistics.median(times)
        mem = f"{mib} MiB" if mib else "< 1 KiB"
        print(f"| {name} | {desc} | {mem} | {t * 1000:,.1f} ms | {1 / t:,.1f} |")


if __name__ == "__main__":
    main()

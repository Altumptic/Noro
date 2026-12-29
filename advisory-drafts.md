# Advisory drafts (not created on GitHub, not published)

## PHB-2026-16: a Dogecoin server could have the difference of an understated coin paid as fee

- **Severity:** Medium
- **Affected:** 4.5.0 to 4.10.3, when sending DOGE
- **Patched:** 4.10.4

**Summary.** A Dogecoin signature does not cover the value of the coin it spends, and the wallet took that value
from the server. Someone in control of the server's answers could have understated a coin, and the difference
would have gone to the miner as fee. It required the user to confirm a DOGE payment at that moment. Keys were
never exposed. No exploitation is known.

**Fix.** The wallet reads the transaction that made each coin, matches it to its id and compares the value before
signing.

**Workaround.** Update to 4.10.4. Until then, do not send DOGE.

## PHB-2026-17: a lock during a password change could split the wallets' protection

- **Severity:** Low
- **Affected:** 4.10.0-beta.7 to 4.10.3, with a key file and more than one wallet
- **Patched:** 4.10.4

**Summary.** A lock while a password change was rewriting the wallets forgot the loaded key file. The wallet
being written could be saved without its second factor, the remaining ones stayed on the old password, and the
new password stayed typed in the form behind the lock screen. Funds and phrases were not exposed.

**Fix.** The passwords and the key file are taken before the first wallet, and the form is emptied at lock.

**Workaround.** Update to 4.10.4. If a lock happened during a change, change the password again with the key file in.

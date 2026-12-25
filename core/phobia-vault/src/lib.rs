//! The Phobia Wallet vault file, formats 2 and 3, read in Rust.
//!
//! This is the first piece of a shared Rust core (`docs/adr/0001-rust-core.md`). It is **not** used by the
//! app yet. It exists to prove, against files the current C# code wrote, that a Rust implementation opens
//! exactly the same vaults, and to measure what that would buy.
//!
//! Layout (608 bytes, fixed): `"UMBV" | version | 3 zero bytes | slot 0 | slot 1`, each slot
//! `salt(16) | nonce(12) | tag(16) | ciphertext(256)`. The key is Argon2id of the NFKC-normalised
//! password, 2 lanes: 64 MiB and 4 passes in version 2, 128 MiB and 3 passes in version 3. The cipher is
//! AES-256-GCM with `"UMBV" | version | slot` as associated
//! data; the plaintext is a big-endian length, the secret, then random filler.
//!
//! One slot may hold a duress decoy, and nothing says which, so both slots are always tried.

use aes_gcm::aead::{AeadInPlace, KeyInit};
use aes_gcm::{Aes256Gcm, Key, Nonce, Tag};
use argon2::{Algorithm, Argon2, Params, Version};
use unicode_normalization::UnicodeNormalization;
use zeroize::Zeroizing;

const MAGIC: &[u8; 4] = b"UMBV";
const HEADER: usize = 8;
const SALT: usize = 16;
const NONCE: usize = 12;
const TAG: usize = 16;
const PAYLOAD: usize = 256;
const SLOT: usize = SALT + NONCE + TAG + PAYLOAD;
const SLOTS: usize = 2;

/// The exact size of a vault file.
pub const FILE_SIZE: usize = HEADER + SLOTS * SLOT;

const LANES: u32 = 2;

/// Why a vault did not open. A wrong password and an empty slot are deliberately the same answer.
#[derive(Debug, PartialEq, Eq)]
pub enum VaultError {
    /// Not a vault file of a known version.
    NotAVault,
    /// The password opens neither slot.
    NotOpened,
    /// The key derivation could not run (for example, not enough memory).
    KeyDerivation,
}

impl std::fmt::Display for VaultError {
    fn fmt(&self, f: &mut std::fmt::Formatter<'_>) -> std::fmt::Result {
        f.write_str(match self {
            Self::NotAVault => "not a vault file",
            Self::NotOpened => "incorrect password or damaged vault",
            Self::KeyDerivation => "the key could not be derived",
        })
    }
}

impl std::error::Error for VaultError {}

/// Opens whichever slot the password unlocks. The returned secret is wiped when dropped.
///
/// Both slots are derived and tried whatever happens, in parallel, so the time taken does not say which
/// slot matched or whether any did.
pub fn open(file: &[u8], password: &str) -> Result<Zeroizing<String>, VaultError> {
    if file.len() != FILE_SIZE || &file[..4] != MAGIC {
        return Err(VaultError::NotAVault);
    }
    cost(file[4])?;

    let password: Zeroizing<String> = Zeroizing::new(password.nfkc().collect());

    let results = std::thread::scope(|scope| {
        let handles: Vec<_> = (0..SLOTS)
            .map(|slot| {
                let password = password.as_bytes();
                scope.spawn(move || open_slot(file, slot, password))
            })
            .collect();
        handles
            .into_iter()
            .map(|h| h.join().unwrap_or(Err(VaultError::KeyDerivation)))
            .collect::<Vec<_>>()
    });

    let mut opened = None;
    for result in results {
        if let Some(secret) = result? {
            opened.get_or_insert(secret);
        }
    }
    opened.ok_or(VaultError::NotOpened)
}

/// Memory (KiB) and passes of a file version.
fn cost(version: u8) -> Result<(u32, u32), VaultError> {
    match version {
        2 => Ok((64 * 1024, 4)),
        3 => Ok((128 * 1024, 3)),
        _ => Err(VaultError::NotAVault),
    }
}

/// The wallet's key derivation, exposed so it can be benchmarked on its own.
pub fn derive_key(
    version: u8,
    password: &[u8],
    salt: &[u8],
) -> Result<Zeroizing<[u8; 32]>, VaultError> {
    let (memory_kib, passes) = cost(version)?;
    let params =
        Params::new(memory_kib, passes, LANES, Some(32)).map_err(|_| VaultError::KeyDerivation)?;
    let mut key = Zeroizing::new([0u8; 32]);
    Argon2::new(Algorithm::Argon2id, Version::V0x13, params)
        .hash_password_into(password, salt, key.as_mut())
        .map_err(|_| VaultError::KeyDerivation)?;
    Ok(key)
}

fn open_slot(
    file: &[u8],
    slot: usize,
    password: &[u8],
) -> Result<Option<Zeroizing<String>>, VaultError> {
    let bytes = &file[HEADER + slot * SLOT..HEADER + (slot + 1) * SLOT];
    let (salt, rest) = bytes.split_at(SALT);
    let (nonce, rest) = rest.split_at(NONCE);
    let (tag, ciphertext) = rest.split_at(TAG);

    let key = derive_key(file[4], password, salt)?;
    let cipher = Aes256Gcm::new(Key::<Aes256Gcm>::from_slice(key.as_ref()));
    let aad = [MAGIC[0], MAGIC[1], MAGIC[2], MAGIC[3], file[4], slot as u8];

    let mut buffer = Zeroizing::new(ciphertext.to_vec());
    if cipher
        .decrypt_in_place_detached(
            Nonce::from_slice(nonce),
            &aad,
            buffer.as_mut_slice(),
            Tag::from_slice(tag),
        )
        .is_err()
    {
        return Ok(None);
    }

    let length = usize::from(u16::from_be_bytes([buffer[0], buffer[1]]));
    if length == 0 || length > PAYLOAD - 2 {
        return Ok(None);
    }

    Ok(std::str::from_utf8(&buffer[2..2 + length])
        .ok()
        .map(|s| Zeroizing::new(s.to_owned())))
}

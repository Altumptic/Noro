//! The same files the C# wallet wrote (`core/fixtures`). The phrases and passwords are public test values.

use phobia_vault::{open, VaultError, FILE_SIZE};

const PHRASE: &str =
    "abandon abandon abandon abandon abandon abandon abandon abandon abandon abandon abandon about";
const DECOY: &str = "legal winner thank year wave sausage worth useful legal winner thank yellow";

fn fixture(name: &str) -> Vec<u8> {
    let path = format!("{}/../fixtures/{name}", env!("CARGO_MANIFEST_DIR"));
    std::fs::read(&path).unwrap_or_else(|e| panic!("{path}: {e}"))
}

#[test]
fn opens_a_vault_written_by_the_wallet() {
    let file = fixture("vault-one.bin");
    assert_eq!(file.len(), FILE_SIZE);
    assert_eq!(
        open(&file, "public-fixture-password-1").unwrap().as_str(),
        PHRASE
    );
}

#[test]
fn each_password_opens_its_own_wallet() {
    let file = fixture("vault-duress.bin");
    assert_eq!(
        open(&file, "public-fixture-password-1").unwrap().as_str(),
        PHRASE
    );
    assert_eq!(
        open(&file, "public-fixture-password-2").unwrap().as_str(),
        DECOY
    );
}

#[test]
fn opens_the_current_version() {
    let file = fixture("vault3-duress.bin");
    assert_eq!(file[4], 3);
    assert_eq!(
        open(&file, "public-fixture-password-1").unwrap().as_str(),
        PHRASE
    );
    assert_eq!(
        open(&file, "public-fixture-password-2").unwrap().as_str(),
        DECOY
    );
}

#[test]
fn the_password_is_normalised_the_same_way() {
    let file = fixture("vault-unicode.bin");
    // Typed with the ligature and circled digits, and typed plainly: NFKC makes them one password.
    assert_eq!(
        open(&file, "пароль-ﬁxture-①②③-2026").unwrap().as_str(),
        PHRASE
    );
    assert_eq!(
        open(&file, "пароль-fixture-123-2026").unwrap().as_str(),
        PHRASE
    );
}

#[test]
fn a_wrong_password_opens_nothing() {
    assert_eq!(
        open(&fixture("vault-one.bin"), "public-fixture-password-2"),
        Err(VaultError::NotOpened)
    );
}

#[test]
fn damaged_or_foreign_bytes_are_refused() {
    let good = fixture("vault-one.bin");
    assert_eq!(
        open(&good[..FILE_SIZE - 1], "x"),
        Err(VaultError::NotAVault)
    );

    let mut wrong_version = good.clone();
    wrong_version[4] = 4;
    assert_eq!(open(&wrong_version, "x"), Err(VaultError::NotAVault));

    // A known version that is not the one it was sealed as: the version is authenticated.
    let mut relabelled = good.clone();
    relabelled[4] = 3;
    assert_eq!(
        open(&relabelled, "public-fixture-password-1"),
        Err(VaultError::NotOpened)
    );

    // One flipped bit in either slot's ciphertext: whichever held the wallet no longer authenticates.
    let mut tampered = good.clone();
    tampered[8 + 44] ^= 1;
    tampered[8 + 300 + 44] ^= 1;
    assert_eq!(
        open(&tampered, "public-fixture-password-1"),
        Err(VaultError::NotOpened)
    );
}

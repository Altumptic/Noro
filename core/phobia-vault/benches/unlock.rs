use criterion::{criterion_group, criterion_main, Criterion};

fn unlock(c: &mut Criterion) {
    let path = format!(
        "{}/../fixtures/vault3-duress.bin",
        env!("CARGO_MANIFEST_DIR")
    );
    let file = std::fs::read(path).expect("fixture");

    let mut group = c.benchmark_group("vault");
    group.sample_size(10);
    group.bench_function("argon2id 128MiB t3 p2", |b| {
        b.iter(|| phobia_vault::derive_key(3, b"public-fixture-password-1", &[7u8; 16]).unwrap())
    });
    group.bench_function("open (both slots)", |b| {
        b.iter(|| phobia_vault::open(&file, "public-fixture-password-1").unwrap())
    });
    group.finish();
}

criterion_group!(benches, unlock);
criterion_main!(benches);

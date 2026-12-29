# Build foreign Rust libraries on ARM64 Linux without CPU emulation.
FROM rust:1-bookworm
RUN apt-get update && apt-get install -y --no-install-recommends \
    gcc-x86-64-linux-gnu libc6-dev-amd64-cross gcc-mingw-w64-x86-64-win32 \
    dpkg-dev rpm file zip unzip && rm -rf /var/lib/apt/lists/*
RUN rustup target add x86_64-unknown-linux-gnu x86_64-pc-windows-gnu
ENV CARGO_TARGET_X86_64_UNKNOWN_LINUX_GNU_LINKER=x86_64-linux-gnu-gcc \
    CARGO_TARGET_X86_64_PC_WINDOWS_GNU_LINKER=x86_64-w64-mingw32-gcc
WORKDIR /build
COPY core/ core/
RUN for target in aarch64-unknown-linux-gnu x86_64-unknown-linux-gnu x86_64-pc-windows-gnu; do \
    cargo build --manifest-path core/Cargo.toml --release --locked --lib --target "$target" || exit 1; done
COPY packaging/ packaging/
COPY app/src/HeatEditor.App/Assets/HeatSim.png app/src/HeatEditor.App/Assets/
ENTRYPOINT ["bash", "packaging/cross.sh"]

# find-my-files engine

Source: https://github.com/P4suta/find-my-files at commit
`05ce0eaf073ec6b0f024438ec7ea112f5e5d50d9`. The upstream engine and
Apache 2.0 license are included here. WinSticker builds the service for its direct installer. The Store and per-user
installation use the current account’s Windows Search index.

The volume worker delays Ready until the journal has replayed through a
recovery target captured after loading or scanning. Build with the Rust
1.97.0 toolchain pinned in `engine/rust-toolchain.toml`.

The WinSticker service uses a separate name, data root, and pipe protocol.
The pipe authenticates the calling user and filters paths and metadata against
that user’s identification token before emitting a page. Raw index counts remain private.

// Decode one bounded, unencrypted member. The caller checks the header, name, length and CRC.
mod bitstream;
mod huffman;
mod lz77;

mod error {
    pub type Result<T> = std::io::Result<T>;
    pub struct ArchiveError;
    impl ArchiveError {
        pub fn decompression_failed(stage: &str, message: &str) -> std::io::Error {
            std::io::Error::new(std::io::ErrorKind::InvalidData, format!("{stage}: {message}"))
        }
    }
}

use std::io::{self, Read, Write};

fn main() -> Result<(), Box<dyn std::error::Error>> {
    let mut args = std::env::args().skip(1);
    let packed = args.next().ok_or("missing length")?.parse::<usize>()?;
    let size = args.next().ok_or("missing size")?.parse::<usize>()?;
    let bits = args.next().ok_or("missing dictionary size")?.parse::<u8>()?;
    if packed > 268_435_456 || size > 268_435_456 || bits > 15 {
        return Err("invalid size".into());
    }
    let mut data = vec![0u8; packed];
    io::stdin().read_exact(&mut data)?;
    let mut reader = bitstream::BitStream::new(data.as_slice(), packed);
    let mut decoder = lz77::Lz77Decoder::new();
    decoder.set_dictionary_size(1 << bits.max(10));
    let bytes = decoder.decompress(&mut reader, size)?;
    if bytes.len() != size {
        return Err("wrong size".into());
    }
    io::stdout().lock().write_all(&bytes)?;
    Ok(())
}

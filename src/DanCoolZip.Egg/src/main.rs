use std::{
    error::Error,
    io::{self, Read, Write},
    path::Path,
};

fn header(out: &mut impl Write, name: &str, size: u64) -> io::Result<()> {
    let name = name.as_bytes();
    if name.is_empty() || name.len() > 65535 || size > i64::MAX as u64 {
        return Err(io::Error::new(
            io::ErrorKind::InvalidData,
            "Invalid entry metadata",
        ));
    }
    out.write_all(&(name.len() as i32).to_le_bytes())?;
    out.write_all(&size.to_le_bytes())?;
    out.write_all(name)
}

// Ask the parent for one supplied password over the pipe, never on the command line.
fn credential(out: &mut impl Write, needed: bool) -> io::Result<Option<String>> {
    if !needed {
        return Ok(None);
    }
    out.write_all(&(-2i32).to_le_bytes())?;
    out.flush()?;
    let mut value = String::new();
    io::stdin().read_to_string(&mut value)?;
    Ok(Some(value))
}

fn run() -> Result<(), Box<dyn Error>> {
    let mut args = std::env::args_os().skip(1);
    let path = args.next().ok_or("Missing archive path")?;
    if args.next().is_some() {
        return Err("Unexpected argument".into());
    }
    let ext = Path::new(&path)
        .extension()
        .and_then(|s| s.to_str())
        .unwrap_or("");
    let mut out = io::stdout();
    if ext.eq_ignore_ascii_case("egg") {
        let mut archive = unegg::EggArchive::open_path(&path)?;
        let key = credential(
            &mut out,
            archive.is_encrypted() || archive.entries().iter().any(|e| e.is_encrypted()),
        )?;
        for entry in archive.entries().iter().filter(|e| e.is_directory()) {
            header(
                &mut out,
                &format!("{}/", entry.file_name.trim_end_matches(['/', '\\'])),
                0,
            )?;
        }
        archive.extract_with(key.as_deref(), |entry| {
            let mut output = io::stdout();
            header(&mut output, &entry.file_name, entry.uncompressed_size)?;
            Ok(Some(Box::new(output)))
        })?;
    } else if ext.eq_ignore_ascii_case("alz") {
        let mut archive = unalz::AlzArchive::open(&path)?;
        if archive.is_truncated() {
            return Err("Truncated archive".into());
        }
        let key = credential(&mut out, archive.is_encrypted())?;
        for index in 0..archive.len() {
            let entry = &archive.entries()[index];
            if entry.is_directory() {
                header(
                    &mut out,
                    &format!("{}/", entry.file_name.trim_end_matches(['/', '\\'])),
                    0,
                )?;
                continue;
            }
            header(&mut out, &entry.file_name, entry.uncompressed_size)?;
            archive.extract_to(index, &mut out, key.as_deref())?;
        }
    } else {
        return Err("Unsupported archive format".into());
    }
    out.write_all(&(-1i32).to_le_bytes())?;
    out.flush()?;
    Ok(())
}
fn main() {
    if let Err(error) = run() {
        if matches!(
            error.downcast_ref::<unegg::EggError>(),
            Some(unegg::EggError::InvalidPassword | unegg::EggError::PasswordNotSet)
        ) || matches!(
            error.downcast_ref::<unalz::AlzError>(),
            Some(unalz::AlzError::InvalidPassword | unalz::AlzError::PasswordNotSet)
        ) {
            std::process::exit(4);
        }
        eprintln!("{error}");
        std::process::exit(1);
    }
}

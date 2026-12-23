//! Parser for native x64 FILE_ID_BOTH_DIR_INFO records. The backing buffer is always initialized.
//! See https://learn.microsoft.com/windows/win32/api/winbase/ns-winbase-file_id_both_dir_info.
pub(super) const MAX_NAME_UNITS: usize = 255;
const FILE_NAME_OFFSET: usize = 104;

pub(super) struct Record {
    pub name: [u16; MAX_NAME_UNITS],
    pub units: usize,
    pub attrs: u32,
    pub file_id: u64,
}

fn number<const N: usize>(raw: &[u8], at: usize) -> Option<[u8; N]> {
    raw.get(at..at.checked_add(N)?)?.try_into().ok()
}

pub(super) fn record(raw: &[u8]) -> Option<(Record, usize)> {
    let next = u32::from_le_bytes(number(raw, 0)?) as usize;
    let attrs = u32::from_le_bytes(number(raw, 56)?);
    let bytes = u32::from_le_bytes(number(raw, 60)?) as usize;
    let file_id = u64::from_le_bytes(number(raw, 96)?);
    let name_end = FILE_NAME_OFFSET.checked_add(bytes)?;
    if bytes == 0
        || !bytes.is_multiple_of(2)
        || bytes / 2 > MAX_NAME_UNITS
        || (next != 0 && (!next.is_multiple_of(8) || next < name_end || next >= raw.len()))
    {
        return None;
    }
    let mut name = [0; MAX_NAME_UNITS];
    for (out, unit) in name
        .iter_mut()
        .zip(raw.get(FILE_NAME_OFFSET..name_end)?.as_chunks::<2>().0)
    {
        *out = u16::from_le_bytes([unit[0], unit[1]]);
    }
    Some((
        Record {
            name,
            units: bytes / 2,
            attrs,
            file_id,
        },
        next,
    ))
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn reads_name_identity_and_aligned_next_record() {
        let mut bytes = [0u8; 224];
        bytes[..4].copy_from_slice(&112u32.to_le_bytes());
        bytes[56..60].copy_from_slice(&32u32.to_le_bytes());
        bytes[60..64].copy_from_slice(&2u32.to_le_bytes());
        bytes[96..104].copy_from_slice(&300u64.to_le_bytes());
        bytes[104..106].copy_from_slice(&0x0416u16.to_le_bytes());
        let (r, next) = record(&bytes).unwrap();
        assert_eq!(
            (r.name[0], r.units, r.attrs, r.file_id, next),
            (0x0416, 1, 32, 300, 112)
        );
        for n in 0..106 {
            assert!(record(&bytes[..n]).is_none());
        }
    }

    #[test]
    fn rejects_invalid_lengths_and_offset_chains() {
        let mut bytes = [0u8; 256];
        bytes[60..64].copy_from_slice(&4u32.to_le_bytes());
        for offset in [1u32, 104, 110, 256, u32::MAX] {
            bytes[..4].copy_from_slice(&offset.to_le_bytes());
            assert!(record(&bytes).is_none());
        }
        bytes[..4].copy_from_slice(&0u32.to_le_bytes());
        for len in [0u32, 1, 513, u32::MAX] {
            bytes[60..64].copy_from_slice(&len.to_le_bytes());
            assert!(record(&bytes).is_none());
        }
    }
}

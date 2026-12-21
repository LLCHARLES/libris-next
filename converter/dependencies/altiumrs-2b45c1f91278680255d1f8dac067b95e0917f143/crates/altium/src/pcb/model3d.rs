//! 3D STEP model embedded in a PCB library.

#[cfg(feature = "serde")]
use serde::{Deserialize, Serialize};

/// A 3D model (typically STEP) referenced by [`super::ComponentBody::model_id`].
#[derive(Debug, Clone, Default)]
#[cfg_attr(feature = "serde", derive(Serialize, Deserialize))]
pub struct Model3d {
    /// GUID linking back to a `ComponentBody`.
    pub id: String,
    /// Original filename (e.g. `"FOO.step"`).
    pub name: String,
    /// Whether the model bytes are embedded in the library file.
    pub is_embedded: bool,
    /// Source kind (typically `"Undefined"` for embedded models).
    pub model_source: String,
    pub rotation_x: f64,
    pub rotation_y: f64,
    pub rotation_z: f64,
    pub dz: i32,
    /// Altium's proprietary checksum (preserved verbatim for round-trip).
    pub checksum: i32,
    /// STEP text (ISO-10303-21). Decompressed on read; compressed on write.
    pub step_data: String,
    /// Preserved raw zlib stream from reading, keyed by a fast fingerprint of
    /// `step_data`, so library merges avoid re-compressing unchanged STEP models.
    #[doc(hidden)]
    #[cfg_attr(feature = "serde", serde(skip))]
    pub cached_zlib: Option<(u64, Vec<u8>)>,
}

impl PartialEq for Model3d {
    fn eq(&self, other: &Self) -> bool {
        self.id == other.id
            && self.name == other.name
            && self.is_embedded == other.is_embedded
            && self.model_source == other.model_source
            && self.rotation_x == other.rotation_x
            && self.rotation_y == other.rotation_y
            && self.rotation_z == other.rotation_z
            && self.dz == other.dz
            && self.checksum == other.checksum
            && self.step_data == other.step_data
    }
}

pub(crate) fn step_fingerprint(bytes: &[u8]) -> u64 {
    let mut hash: u64 = 0xcbf29ce484222325 ^ (bytes.len() as u64);
    let mut chunks = bytes.chunks_exact(8);
    for chunk in chunks.by_ref() {
        let word = u64::from_le_bytes(chunk.try_into().unwrap());
        hash = (hash ^ word).wrapping_mul(0x100000001b3);
    }
    for &b in chunks.remainder() {
        hash = (hash ^ (b as u64)).wrapping_mul(0x100000001b3);
    }
    hash
}

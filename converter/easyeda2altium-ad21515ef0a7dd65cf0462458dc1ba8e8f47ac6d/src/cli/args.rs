use clap::Parser;

use crate::error::{Error, Result};

#[derive(Debug, Parser)]
#[command(
    name = "easyeda2altium",
    about = "Convert LCSC/EasyEDA components into Altium .SchLib / .PcbLib"
)]
pub struct Args {
    /// One or more LCSC component IDs (e.g. C2040 C25744).
    #[arg(long = "lcsc_id", num_args = 1.., required_unless_present_any = ["index_request", "search_index", "describe", "merge_libraries", "detect_library_changes", "extract_component", "preview_geometry"])]
    pub lcsc_id: Vec<String>,

    /// Offline library folder scan requested by the desktop plugin.
    #[arg(long = "index-request", conflicts_with_all = ["lcsc_id", "symbol", "footprint", "three_d", "full"])]
    pub index_request: Option<String>,

    /// Search a segmented local catalog entirely offline.
    #[arg(long = "search-index", conflicts_with_all = ["lcsc_id", "index_request", "describe", "preview_geometry", "symbol", "footprint", "three_d", "full"])]
    pub search_index: Option<String>,

    /// Merge downloaded pairs offline into one schematic and one PCB library.
    #[arg(long = "merge-libraries", conflicts_with_all = ["lcsc_id", "index_request", "search_index", "describe", "preview_geometry", "symbol", "footprint", "three_d", "full", "cad_source"])]
    pub merge_libraries: Option<String>,

    /// Detect component-level edits in a user-modified total library (offline).
    #[arg(long = "detect-library-changes", conflicts_with_all = ["lcsc_id", "index_request", "search_index", "describe", "preview_geometry", "merge_libraries", "symbol", "footprint", "three_d", "full", "cad_source"])]
    pub detect_library_changes: Option<String>,

    /// Extract one component pair from a total library (offline).
    #[arg(long = "extract-component", conflicts_with_all = ["lcsc_id", "index_request", "search_index", "describe", "preview_geometry", "merge_libraries", "detect_library_changes", "symbol", "footprint", "three_d", "full", "cad_source"])]
    pub extract_component: Option<String>,

    /// Fetch only verified supplier description, for background enrichment.
    #[arg(long, conflicts_with_all = ["lcsc_id", "index_request", "symbol", "footprint", "three_d", "full"])]
    pub describe: Option<String>,

    /// Emit preview geometry JSON (symbol/footprint/3D mesh) for one component.
    #[arg(long = "preview-geometry", conflicts_with_all = ["lcsc_id", "index_request", "search_index", "merge_libraries", "detect_library_changes", "extract_component", "describe", "symbol", "footprint", "three_d", "full"])]
    pub preview_geometry: Option<String>,

    /// Emit symbol library (.SchLib).
    #[arg(long)]
    pub symbol: bool,

    /// Emit footprint library (.PcbLib).
    #[arg(long)]
    pub footprint: bool,

    /// Emit 3D model (embedded STEP in .PcbLib's Library/Models).
    #[arg(long = "3d")]
    pub three_d: bool,

    /// Emit symbol + footprint + 3D model.
    #[arg(long)]
    pub full: bool,

    /// Output basename. `--output /tmp/lib` produces /tmp/lib.SchLib and
    /// /tmp/lib.PcbLib. Defaults to ~/Documents/easyeda2altium/easyeda2altium.
    #[arg(long)]
    pub output: Option<String>,

    /// Replace existing output files.
    #[arg(long)]
    pub overwrite: bool,

    #[arg(long = "footprint-id")]
    pub footprint_id: Option<String>,

    /// Cache API responses in ./.easyeda_cache/ to skip network on repeats.
    #[arg(long = "use-cache")]
    pub use_cache: bool,

    /// Persistent official source cache directory.
    #[arg(long = "cache-dir")]
    pub cache_dir: Option<String>,
    /// Ignore recent cached CAD/product data and fetch current source.
    #[arg(long = "refresh-source")]
    pub refresh_source: bool,
    /// Verified, immutable CAD envelope supplied by the desktop pipeline.
    #[arg(long = "cad-source", conflicts_with_all = ["index_request", "describe", "refresh_source"])]
    pub cad_source: Option<String>,
    /// Bypass product-description cache; quick conversion still does not fetch descriptions.
    #[arg(long = "refresh-description", conflicts_with = "index_request")]
    pub refresh_description: bool,
    /// Embed only an already-cached STEP; never request a model over the network.
    #[arg(long = "3d-cached")]
    pub three_d_cached: bool,

    /// Add custom symbol parameters: --custom-field 'Manufacturer:TI' 'Tol:1%'.
    #[arg(long = "custom-field", num_args = 0..)]
    pub custom_field: Vec<String>,

    /// Strip CJK ideographs (and any wrapping parens/whitespace) from
    /// human-visible strings.
    #[arg(long = "strip-chinese")]
    pub strip_chinese: bool,

    /// Optional visual profile for newly converted schematic symbols.
    #[arg(long = "appearance")]
    pub appearance: Option<String>,

    /// Font name to use for all text in the emitted .SchLib and .PcbLib.
    #[arg(long = "font")]
    pub font: Option<String>,
}

impl Args {
    pub fn validate(&self) -> Result<()> {
        if let Some(identity) = &self.footprint_id {
            if self.lcsc_id.len() != 1 || identity.is_empty() || identity.len() > 63
                || !identity.bytes().all(|value| value.is_ascii_alphanumeric() || value == b'_')
                || !(self.full || (self.symbol && self.footprint)) {
                return Err(Error::InvalidArg("--footprint-id requires one component, a symbol/footprint pair, and 1-63 ASCII letters, digits or underscores".into()));
            }
        }
        for id in &self.lcsc_id {
            if !id.starts_with('C') {
                return Err(Error::InvalidArg(format!(
                    "lcsc_id '{}' must start with 'C'",
                    id
                )));
            }
        }
        Ok(())
    }

    pub fn parsed_custom_fields(&self) -> Result<Vec<(String, String)>> {
        let mut out = Vec::with_capacity(self.custom_field.len());
        for raw in &self.custom_field {
            let (k, v) = raw
                .split_once(':')
                .ok_or_else(|| Error::InvalidArg(format!("custom-field '{}' missing ':'", raw)))?;
            let k = k.trim().to_string();
            let v = v.trim().to_string();
            if k.is_empty() {
                return Err(Error::InvalidArg(format!(
                    "custom-field '{}' has empty key",
                    raw
                )));
            }
            out.push((k, v));
        }
        Ok(out)
    }
}

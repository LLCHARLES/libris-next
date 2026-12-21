//! Component-level change detection and extraction for user-edited libraries.
//!
//! Local prototype for the "adopt user edits" flow: a total library the user
//! edited in Altium Designer is compared, component by component, against a
//! baseline (an unedited total library or a downloaded pair). Comparison uses
//! parsed component content with volatile fields (GUIDs, source paths, font
//! slot numbers, model IDs) normalized away, so an AD re-save alone does not
//! count as a change. A changed component can then be extracted as a
//! standalone SchLib/PcbLib pair that keeps its LS names, the
//! symbol-to-footprint link and its embedded 3D model, ready to be stored as
//! a user override and merged ahead of the downloaded original.

use std::{collections::{BTreeMap, BTreeSet}, path::Path};

use altium::{pcb, sch};
use serde::{Deserialize, Serialize};

use crate::{Error, Result};

fn invalid(message: &str) -> Error {
    Error::InvalidArg(message.into())
}

fn bytes(path: &str) -> Result<Vec<u8>> {
    if std::fs::metadata(path)?.len() > 512 * 1024 * 1024 {
        return Err(invalid("single input library exceeds 512 MB"));
    }
    Ok(std::fs::read(path)?)
}

/// Identity of one part across the edited library and the baseline. Names in
/// the edited total library are the LS aliases; the baseline may be a
/// downloaded pair whose internal names differ, hence the separate fields.
#[derive(Deserialize, Clone)]
#[serde(rename_all = "PascalCase")]
pub struct Identity {
    pub code: String,
    pub symbol_name: String,
    pub footprint_name: String,
    #[serde(default)]
    pub baseline_symbol_name: Option<String>,
    #[serde(default)]
    pub baseline_footprint_name: Option<String>,
}

#[derive(Deserialize)]
#[serde(rename_all = "PascalCase")]
pub struct DetectRequest {
    pub edited_symbol_path: String,
    pub edited_footprint_path: String,
    pub baseline_symbol_path: String,
    pub baseline_footprint_path: String,
    /// Optional explicit identities. When empty, identities are derived from
    /// the edited library: code from the symbol's `LCSC Part` parameter
    /// (legacy `LS_C<digits>_` names still recognised) and the footprint
    /// from the symbol's PCBLIB implementation.
    #[serde(default)]
    pub identities: Vec<Identity>,
}

#[derive(Serialize, Deserialize, Clone, PartialEq, Eq, Debug)]
#[serde(rename_all = "PascalCase")]
pub struct Change {
    pub code: Option<String>,
    pub symbol_name: String,
    pub footprint_name: Option<String>,
    /// "modified" | "unchanged" | "only-in-edited" | "only-in-baseline"
    pub status: String,
    pub symbol_changed: bool,
    pub footprint_changed: bool,
}

#[derive(Serialize, Deserialize)]
#[serde(rename_all = "PascalCase")]
pub struct DetectReport {
    pub schema_version: u32,
    pub changes: Vec<Change>,
}

#[derive(Deserialize)]
#[serde(rename_all = "PascalCase")]
pub struct ExtractRequest {
    pub symbol_path: String,
    pub footprint_path: String,
    pub symbol_name: String,
    /// Defaults to the footprint named by the symbol's PCBLIB implementation.
    #[serde(default)]
    pub footprint_name: Option<String>,
}

#[derive(Serialize, Deserialize)]
#[serde(rename_all = "PascalCase")]
pub struct ExtractSummary {
    pub schema_version: u32,
    pub symbol_name: String,
    pub footprint_name: String,
    pub models: usize,
}

fn valid_code(code: &str) -> bool {
    code.len() >= 2 && code.starts_with('C') && code[1..].bytes().all(|b| b.is_ascii_digit())
}

/// Identity of a component: the `LCSC Part` parameter written at conversion
/// time. Symbol names are human model names now, so the name no longer
/// carries the code; legacy `LS_C<digits>_...` names (already placed /
/// adopted / cached libraries) are still recognised as a fallback.
fn code_from_symbol(symbol: &sch::Component) -> Option<String> {
    symbol
        .parameters
        .iter()
        .find(|parameter| parameter.name.eq_ignore_ascii_case("LCSC Part"))
        .map(|parameter| parameter.value.trim().to_ascii_uppercase())
        .filter(|code| valid_code(code))
        .or_else(|| code_from_symbol_name(&symbol.name))
}

fn code_from_symbol_name(name: &str) -> Option<String> {
    let rest = name.strip_prefix("LS_")?;
    let (code, _) = rest.split_once('_')?;
    if code.len() >= 2 && code.starts_with('C') && code[1..].bytes().all(|b| b.is_ascii_digit()) {
        Some(code.to_string())
    } else {
        None
    }
}

fn linked_footprint(symbol: &sch::Component) -> Option<String> {
    symbol
        .implementations
        .iter()
        .find(|m| m.model_type.as_deref().is_some_and(|t| t.eq_ignore_ascii_case("PCBLIB")))
        .and_then(|m| m.model_name.clone())
        .filter(|n| !n.is_empty())
}

/// Canonical content fingerprint of a symbol: parsed component with volatile
/// and identity fields cleared, so the same content under an LS alias and
/// under its downloaded name fingerprints identically.
fn symbol_fingerprint(component: &sch::Component) -> String {
    let mut c = component.clone();
    c.name.clear();
    c.lib_reference = None;
    c.library_path = None;
    c.source_library_name = None;
    c.sheet_part_file_name = None;
    c.target_file_name = None;
    c.database_library_name = None;
    c.database_table_name = None;
    c.library_identifier = None;
    c.vault_guid = None;
    c.item_guid = None;
    c.revision_guid = None;
    c.unique_id = None;
    c.symbol_item_guid = None;
    c.symbol_items_guid = None;
    c.symbol_revision_guid = None;
    c.symbol_vault_guid = None;
    c.vault_hrid = None;
    c.generic_component_template_guid = None;
    // PinTextData is a raw copy of pin font fields; AD and the converter
    // writer disagree on when it is present, so it must not count as change.
    c.additional_streams.retain(|k, _| !k.eq_ignore_ascii_case("PinTextData"));
    for pin in &mut c.pins {
        // Font slot numbers depend on the host library's font table.
        pin.name_font_mode = 0;
        pin.name_custom_font_id = 0;
        pin.designator_font_mode = 0;
        pin.designator_custom_font_id = 0;
    }
    macro_rules! clear_font {
        ($items:expr) => {
            for value in $items {
                value.font_id = 0;
            }
        };
    }
    clear_font!(&mut c.labels);
    clear_font!(&mut c.net_labels);
    clear_font!(&mut c.parameters);
    clear_font!(&mut c.text_frames);
    clear_font!(&mut c.power_objects);
    for model in &mut c.implementations {
        if model.model_type.as_deref().is_some_and(|t| t.eq_ignore_ascii_case("PCBLIB")) {
            model.model_name = None;
            model.data_file_entities.clear();
        }
    }
    for record in &mut c.raw_records {
        // Normalize FONTID=<n> inside parameter records for the same reason.
        let text = String::from_utf8_lossy(&record.bytes).into_owned();
        let mut out = String::with_capacity(text.len());
        for (i, part) in text.split('|').enumerate() {
            if i > 0 {
                out.push('|');
            }
            match part.split_once('=') {
                Some((k, _)) if k.eq_ignore_ascii_case("FONTID") => {
                    out.push_str(k);
                    out.push_str("=0");
                }
                _ => out.push_str(part),
            }
        }
        record.bytes = out.into_bytes();
    }
    format!("{c:?}")
}

/// Canonical content fingerprint of a footprint, including the STEP content
/// of embedded models it references (model IDs themselves are volatile).
fn footprint_fingerprint(component: &pcb::Component, models: &[pcb::Model3d]) -> String {
    let mut c = component.clone();
    c.name.clear();
    c.pattern = None;
    c.unique_id = None;
    c.item_guid = None;
    c.item_revision_guid = None;
    c.vault_guid = None;
    c.source_comp_design_item_id = None;
    c.source_component_library = None;
    c.source_footprint_library = None;
    c.source_lib_reference = None;
    c.source_unique_id = None;
    c.model_hash = None;
    c.package_specific_hash = None;
    c.additional_streams.clear();
    let mut step_hashes = Vec::new();
    for body in &mut c.component_bodies {
        body.unique_id = None;
        if let Some(id) = body.model_id.take() {
            if let Some(model) = models.iter().find(|m| m.id == id) {
                step_hashes.push(format!(
                    "{}|{}|{}|{}|{}",
                    model.name, model.rotation_x, model.rotation_y, model.rotation_z, model.step_data
                ));
            }
        }
        body.model_checksum = 0;
    }
    for pad in &mut c.pads {
        pad.net = None;
        pad.net_index = 0;
        pad.component_index = 0;
        // Writer artifact: the converter writer emits a size/shape block
        // that AD's own save may omit, with identical pad geometry.
        pad.has_size_shape_block = false;
    }
    for text in &mut c.texts {
        // Index into the library wide-string table; the text itself is kept.
        text.wide_string_index = 0;
        text.net_index = 0;
        text.component_index = 0;
    }
    format!("{c:?}|{step_hashes:?}")
}

struct Pair {
    code: Option<String>,
    symbol_name: String,
    footprint_name: Option<String>,
    symbol_fp: String,
    footprint_fp: Option<String>,
}

fn collect_pairs(
    sch_lib: &sch::Library,
    pcb_lib: &pcb::Library,
) -> BTreeMap<String, Pair> {
    let mut pairs = BTreeMap::new();
    for symbol in &sch_lib.components {
        let footprint_name = linked_footprint(symbol);
        let footprint_fp = footprint_name
            .as_deref()
            .and_then(|n| pcb_lib.component(n))
            .map(|f| footprint_fingerprint(f, &pcb_lib.models));
        pairs.insert(
            symbol.name.to_lowercase(),
            Pair {
                code: code_from_symbol(symbol),
                symbol_name: symbol.name.clone(),
                footprint_name,
                symbol_fp: symbol_fingerprint(symbol),
                footprint_fp,
            },
        );
    }
    pairs
}

pub fn detect(request: &DetectRequest) -> Result<DetectReport> {
    let edited_sch = sch::Library::from_bytes(bytes(&request.edited_symbol_path)?)?;
    let edited_pcb = pcb::Library::from_bytes(bytes(&request.edited_footprint_path)?)?;
    let baseline_sch = sch::Library::from_bytes(bytes(&request.baseline_symbol_path)?)?;
    let baseline_pcb = pcb::Library::from_bytes(bytes(&request.baseline_footprint_path)?)?;
    let edited = collect_pairs(&edited_sch, &edited_pcb);
    let baseline = collect_pairs(&baseline_sch, &baseline_pcb);

    // Resolve the identity list: explicit identities win; otherwise derive
    // one entry per edited symbol and add baseline-only symbols at the end.
    let mut rows: Vec<(Option<String>, String, Option<String>, String, Option<String>)> = Vec::new();
    // (code, edited symbol, edited footprint, baseline symbol key, baseline footprint name)
    if request.identities.is_empty() {
        // Match edited to baseline by LCSC code when both sides carry one
        // (names may differ across naming generations: LS_ alias vs model
        // name), else by symbol name as before.
        let baseline_by_code: BTreeMap<&str, &Pair> = baseline
            .values()
            .filter_map(|pair| pair.code.as_deref().map(|code| (code, pair)))
            .collect();
        let mut matched_baseline: BTreeSet<String> = BTreeSet::new();
        for pair in edited.values() {
            let baseline_pair = pair
                .code
                .as_deref()
                .and_then(|code| baseline_by_code.get(code).copied())
                .or_else(|| baseline.get(&pair.symbol_name.to_lowercase()));
            if let Some(baseline_pair) = baseline_pair {
                matched_baseline.insert(baseline_pair.symbol_name.to_lowercase());
            }
            rows.push((
                pair.code.clone(),
                pair.symbol_name.clone(),
                pair.footprint_name.clone(),
                baseline_pair
                    .map(|pair| pair.symbol_name.to_lowercase())
                    .unwrap_or_else(|| pair.symbol_name.to_lowercase()),
                baseline_pair
                    .and_then(|pair| pair.footprint_name.clone())
                    .or_else(|| pair.footprint_name.clone()),
            ));
        }
        for pair in baseline.values() {
            if !matched_baseline.contains(&pair.symbol_name.to_lowercase())
                && !edited.contains_key(&pair.symbol_name.to_lowercase())
            {
                rows.push((
                    pair.code.clone(),
                    pair.symbol_name.clone(),
                    pair.footprint_name.clone(),
                    pair.symbol_name.to_lowercase(),
                    pair.footprint_name.clone(),
                ));
            }
        }
    } else {
        for id in &request.identities {
            rows.push((
                Some(id.code.clone()),
                id.symbol_name.clone(),
                Some(id.footprint_name.clone()),
                id.baseline_symbol_name
                    .clone()
                    .unwrap_or_else(|| id.symbol_name.clone())
                    .to_lowercase(),
                Some(
                    id.baseline_footprint_name
                        .clone()
                        .unwrap_or_else(|| id.footprint_name.clone()),
                ),
            ));
        }
    }

    let mut changes = Vec::new();
    for (code, symbol_name, footprint_name, baseline_key, baseline_footprint) in rows {
        let e = edited.get(&symbol_name.to_lowercase());
        let b = baseline.get(&baseline_key);
        // When the baseline is a downloaded pair its footprint fingerprint is
        // keyed through its own symbol; fall back to a direct footprint lookup
        // if the baseline symbol name did not match.
        let baseline_footprint_fp = b
            .and_then(|p| p.footprint_fp.clone())
            .or_else(|| {
                baseline_footprint
                    .as_deref()
                    .and_then(|n| baseline_pcb.component(n))
                    .map(|f| footprint_fingerprint(f, &baseline_pcb.models))
            });
        let (status, symbol_changed, footprint_changed) = match (e, b) {
            (Some(e), Some(b)) => {
                let sc = e.symbol_fp != b.symbol_fp;
                let fc = e.footprint_fp != baseline_footprint_fp;
                (
                    if sc || fc { "modified" } else { "unchanged" },
                    sc,
                    fc,
                )
            }
            (Some(_), None) => ("only-in-edited", true, true),
            (None, Some(_)) => ("only-in-baseline", false, false),
            (None, None) => ("only-in-baseline", false, false),
        };
        changes.push(Change {
            code,
            symbol_name,
            footprint_name,
            status: status.to_string(),
            symbol_changed,
            footprint_changed,
        });
    }
    changes.sort_by(|a, b| a.symbol_name.cmp(&b.symbol_name));
    Ok(DetectReport { schema_version: 1, changes })
}

pub fn run_detect(request_path: &Path, output: &Path) -> Result<()> {
    if std::fs::metadata(request_path)?.len() > 16 * 1024 * 1024 {
        return Err(invalid("detect request exceeds size limit"));
    }
    let request: DetectRequest = serde_json::from_slice(&std::fs::read(request_path)?)?;
    let report = detect(&request)?;
    std::fs::write(output, serde_json::to_vec_pretty(&report)?)?;
    let modified = report.changes.iter().filter(|c| c.status == "modified").count();
    eprintln!(
        "detect-library-changes: {} components, {} modified",
        report.changes.len(),
        modified
    );
    Ok(())
}

/// Extract one component pair, keeping names, link and embedded models.
pub fn extract(request: &ExtractRequest, output: &Path) -> Result<ExtractSummary> {
    let mut sch_lib = sch::Library::from_bytes(bytes(&request.symbol_path)?)?;
    let mut pcb_lib = pcb::Library::from_bytes(bytes(&request.footprint_path)?)?;
    if !sch_lib.embedded_images.is_empty()
        || sch_lib.raw_storage_stream.is_some()
        || sch_lib.components.iter().any(|c| !c.images.is_empty())
    {
        return Err(invalid("embedded schematic images require a resource-aware importer"));
    }
    let symbol = sch_lib
        .component(&request.symbol_name)
        .cloned()
        .ok_or_else(|| invalid("symbol not found in edited library"))?;
    let footprint_name = request
        .footprint_name
        .clone()
        .or_else(|| linked_footprint(&symbol))
        .ok_or_else(|| invalid("symbol has no PCBLIB implementation to extract"))?;
    let footprint = pcb_lib
        .component(&footprint_name)
        .cloned()
        .ok_or_else(|| invalid("footprint not found in edited library"))?;

    let used_models: BTreeSet<String> = footprint
        .component_bodies
        .iter()
        .filter(|b| b.model_embed)
        .filter_map(|b| b.model_id.clone())
        .collect();
    let models: Vec<pcb::Model3d> = pcb_lib
        .models
        .iter()
        .filter(|m| used_models.contains(&m.id))
        .cloned()
        .collect();
    if models.len() != used_models.len() {
        return Err(invalid("embedded model resource is missing"));
    }

    sch_lib.components = vec![symbol];
    sch_lib
        .section_keys
        .retain(|name, _| name.eq_ignore_ascii_case(&request.symbol_name));
    pcb_lib.components = vec![footprint];
    pcb_lib.models = models;
    pcb_lib
        .section_keys
        .retain(|name, _| name.eq_ignore_ascii_case(&footprint_name));

    let sch_bytes = sch_lib.to_bytes()?;
    let pcb_bytes = pcb_lib.to_bytes()?;
    let reread_sch = sch::Library::from_bytes(sch_bytes.clone())?;
    let reread_pcb = pcb::Library::from_bytes(pcb_bytes.clone())?;
    if reread_sch.components.len() != 1 || reread_pcb.components.len() != 1 {
        return Err(invalid("extracted library readback failed"));
    }
    if linked_footprint(&reread_sch.components[0]).as_deref() != Some(footprint_name.as_str()) {
        return Err(invalid("extracted symbol lost its footprint link"));
    }
    std::fs::write(output.with_extension("SchLib"), sch_bytes)?;
    std::fs::write(output.with_extension("PcbLib"), pcb_bytes)?;
    Ok(ExtractSummary {
        schema_version: 1,
        symbol_name: request.symbol_name.clone(),
        footprint_name,
        models: reread_pcb.models.len(),
    })
}

pub fn run_extract(request_path: &Path, output: &Path) -> Result<()> {
    if std::fs::metadata(request_path)?.len() > 16 * 1024 * 1024 {
        return Err(invalid("extract request exceeds size limit"));
    }
    let request: ExtractRequest = serde_json::from_slice(&std::fs::read(request_path)?)?;
    let summary = extract(&request, output)?;
    std::fs::write(
        output.with_extension("extracted.json"),
        serde_json::to_vec_pretty(&summary)?,
    )?;
    eprintln!(
        "extract-component: {} / {} ({} models)",
        summary.symbol_name, summary.footprint_name, summary.models
    );
    Ok(())
}

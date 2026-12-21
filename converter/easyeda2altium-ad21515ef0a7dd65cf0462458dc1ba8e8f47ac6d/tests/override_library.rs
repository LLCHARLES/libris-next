use std::path::{Path, PathBuf};

use altium::{coord::CoordPoint, pcb, sch};
use easyeda2altium::override_library::{detect, extract, DetectRequest, ExtractRequest, Identity};
use easyeda2altium::unified_library::{merge, Input, Request};

fn folder() -> PathBuf {
    static NEXT: std::sync::atomic::AtomicU64 = std::sync::atomic::AtomicU64::new(0);
    let p = std::env::temp_dir().join(format!(
        "ls-override-{}-{}-{}",
        std::process::id(),
        std::time::SystemTime::now()
            .duration_since(std::time::UNIX_EPOCH)
            .unwrap()
            .as_nanos(),
        NEXT.fetch_add(1, std::sync::atomic::Ordering::Relaxed)
    ));
    std::fs::create_dir(&p).unwrap();
    p
}

/// One-component total library in LS-alias form, optionally with the user
/// edits applied (pin 2 renamed, pad 2 moved).
fn total(root: &Path, stem: &str, edited: bool) -> (String, String) {
    total_named(root, stem, edited, "LS_C12345_0123456789abcdef0123", "LS_C12345_0123456789abcdef0123")
}

fn total_named(root: &Path, stem: &str, edited: bool, symbol_name: &str, footprint_name: &str) -> (String, String) {
    let mut sch_lib = sch::Library::default();
    for (key, value) in [("FontIdCount", "1"), ("FontName1", "Times New Roman"), ("Size1", "10")] {
        sch_lib.file_header_parameters.insert(key.into(), value.into());
    }
    let mut symbol = sch::Component::new(symbol_name);
    symbol.lib_reference = Some(symbol_name.into());
    symbol.add_default_labels("U", 1);
    for n in 1..=3 {
        symbol.pins.push(sch::Pin {
            name: Some(if edited && n == 2 { "6".into() } else { n.to_string() }),
            designator: Some(n.to_string()),
            ..Default::default()
        });
    }
    symbol.implementations.push(sch::Implementation {
        model_type: Some("PCBLIB".into()),
        model_name: Some(footprint_name.into()),
        ..Default::default()
    });
    sch_lib.components.push(symbol);

    let mut pcb_lib = pcb::Library::default();
    let mut footprint = pcb::Component::new(footprint_name);
    for n in 1..=3 {
        footprint.pads.push(pcb::primitives::Pad {
            designator: Some(n.to_string()),
            location: CoordPoint::mils(if edited && n == 2 { -60.0 } else { n as f64 * 100.0 }, 0.0),
            ..Default::default()
        });
    }
    footprint.component_bodies.push(pcb::primitives::ComponentBody {
        model_embed: true,
        model_id: Some("model-1".into()),
        ..Default::default()
    });
    pcb_lib.components.push(footprint);
    pcb_lib.models.push(pcb::Model3d {
        id: "model-1".into(),
        is_embedded: true,
        step_data: "ISO-10303-21;HEADER;ENDSEC;DATA;ENDSEC;END-ISO-10303-21;".into(),
        ..Default::default()
    });

    let s = root.join(format!("{stem}.SchLib"));
    let p = root.join(format!("{stem}.PcbLib"));
    std::fs::write(&s, sch_lib.to_bytes().unwrap()).unwrap();
    std::fs::write(&p, pcb_lib.to_bytes().unwrap()).unwrap();
    (s.to_string_lossy().into(), p.to_string_lossy().into())
}

#[test]
fn detect_extract_and_override_merge_win() {
    let dir = folder();
    let (edited_sch, edited_pcb) = total(&dir, "edited", true);
    let (baseline_sch, baseline_pcb) = total(&dir, "baseline", false);

    let report = detect(&DetectRequest {
        edited_symbol_path: edited_sch.clone(),
        edited_footprint_path: edited_pcb.clone(),
        baseline_symbol_path: baseline_sch.clone(),
        baseline_footprint_path: baseline_pcb.clone(),
        identities: vec![],
    })
    .unwrap();
    assert_eq!(report.changes.len(), 1);
    let change = &report.changes[0];
    assert_eq!(change.code.as_deref(), Some("C12345"));
    assert_eq!(change.status, "modified");
    assert!(change.symbol_changed && change.footprint_changed);

    // Identical libraries report no change (AD re-save alone is not a change).
    let same = detect(&DetectRequest {
        edited_symbol_path: edited_sch.clone(),
        edited_footprint_path: edited_pcb.clone(),
        baseline_symbol_path: edited_sch.clone(),
        baseline_footprint_path: edited_pcb.clone(),
        identities: vec![],
    })
    .unwrap();
    assert_eq!(same.changes[0].status, "unchanged");

    let output = dir.join("Override");
    let summary = extract(
        &ExtractRequest {
            symbol_path: edited_sch,
            footprint_path: edited_pcb,
            symbol_name: "LS_C12345_0123456789abcdef0123".into(),
            footprint_name: None,
        },
        &output,
    )
    .unwrap();
    assert_eq!(summary.models, 1);
    let extracted_sch =
        sch::Library::from_bytes(std::fs::read(output.with_extension("SchLib")).unwrap()).unwrap();
    assert_eq!(extracted_sch.components.len(), 1);
    assert_eq!(extracted_sch.components[0].pins[1].name.as_deref(), Some("6"));

    // Override first, baseline total second: the edited pin/pad must win.
    let merged = dir.join("merged");
    merge(
        &Request {
            model_namespace: "aabbccddeeff00112233445566778899".into(),
            entries: vec![
                Input {
                    code: Some("C12345".into()),
                    symbol_name: Some("LS_C12345_0123456789abcdef0123".into()),
                    symbol_alias: Some("LS_C12345_0123456789abcdef0123".into()),
                    footprint_name: Some("LS_C12345_0123456789abcdef0123".into()),
                    footprint_alias: Some("LS_C12345_0123456789abcdef0123".into()),
                    symbol_path: output.with_extension("SchLib").to_string_lossy().into(),
                    footprint_path: output.with_extension("PcbLib").to_string_lossy().into(),
                    footprint_content_hash: None,
                    designator: Some("TP?".into()),
                },
                Input {
                    code: None,
                    symbol_name: None,
                    symbol_alias: None,
                    footprint_name: None,
                    footprint_alias: None,
                    symbol_path: baseline_sch,
                    footprint_path: baseline_pcb,
                    footprint_content_hash: None,
                    designator: None,
                },
            ],
        },
        &merged,
    )
    .unwrap();
    let merged_sch =
        sch::Library::from_bytes(std::fs::read(merged.with_extension("SchLib")).unwrap()).unwrap();
    assert_eq!(merged_sch.components.len(), 1);
    assert_eq!(merged_sch.components[0].pins[1].name.as_deref(), Some("6"));
    // Designator 覆盖值写进符号参数（local.18 放置生效）。
    assert_eq!(merged_sch.components[0].designator_prefix.as_deref(), Some("TP?"));
    assert!(merged_sch.components[0].parameters.iter().any(|p| p.name == "Designator" && p.value == "TP?"));
    let merged_pcb =
        pcb::Library::from_bytes(std::fs::read(merged.with_extension("PcbLib")).unwrap()).unwrap();
    assert_eq!(merged_pcb.components[0].pads[1].location, CoordPoint::mils(-60.0, 0.0));
    std::fs::remove_dir_all(dir).unwrap();
}

#[test]
fn explicit_identity_matches_downloaded_baseline_names() {
    let dir = folder();
    let (edited_sch, edited_pcb) = total(&dir, "edited", true);
    // Baseline as a downloaded pair: same content, non-LS internal names.
    let (baseline_sch, baseline_pcb) = total_named(&dir, "baseline", true, "ORIGINAL_SYMBOL", "ORIGINAL_FOOTPRINT");

    let report = detect(&DetectRequest {
        edited_symbol_path: edited_sch,
        edited_footprint_path: edited_pcb,
        baseline_symbol_path: baseline_sch,
        baseline_footprint_path: baseline_pcb,
        identities: vec![Identity {
            code: "C12345".into(),
            symbol_name: "LS_C12345_0123456789abcdef0123".into(),
            footprint_name: "LS_C12345_0123456789abcdef0123".into(),
            baseline_symbol_name: Some("ORIGINAL_SYMBOL".into()),
            baseline_footprint_name: Some("ORIGINAL_FOOTPRINT".into()),
        }],
    })
    .unwrap();
    assert_eq!(report.changes[0].status, "unchanged");
    std::fs::remove_dir_all(dir).unwrap();
}

/// Rewrite a total library's symbol with a model name and an `LCSC Part`
/// parameter, as new conversions produce.
fn with_lcsc_part(sch_path: &str, code: &str) {
    let mut lib = sch::Library::from_bytes(std::fs::read(sch_path).unwrap()).unwrap();
    lib.components[0].parameters.push(sch::Parameter {
        name: "LCSC Part".into(),
        value: code.into(),
        ..Default::default()
    });
    std::fs::write(sch_path, lib.to_bytes().unwrap()).unwrap();
}

#[test]
fn identity_comes_from_lcsc_part_parameter_with_legacy_name_compat() {
    let dir = folder();
    // New naming: model symbol name, source footprint name, code only in
    // the LCSC Part parameter.
    let (edited_sch, edited_pcb) = total_named(&dir, "edited", true, "SN6505BQDBVRQ1", "SOT-23-6");
    with_lcsc_part(&edited_sch, "C1849490");
    let (baseline_sch, baseline_pcb) = total_named(&dir, "baseline", false, "SN6505BQDBVRQ1", "SOT-23-6");
    with_lcsc_part(&baseline_sch, "C1849490");
    let report = detect(&DetectRequest {
        edited_symbol_path: edited_sch.clone(),
        edited_footprint_path: edited_pcb.clone(),
        baseline_symbol_path: baseline_sch,
        baseline_footprint_path: baseline_pcb,
        identities: vec![],
    })
    .unwrap();
    assert_eq!(report.changes.len(), 1);
    assert_eq!(report.changes[0].code.as_deref(), Some("C1849490"));
    assert_eq!(report.changes[0].status, "modified");

    // Cross-generation: edited library still uses the legacy LS_ name (no
    // parameter), baseline uses the model name with the parameter. The
    // code matches them up instead of reporting only-in-edited/baseline.
    let (legacy_sch, legacy_pcb) =
        total_named(&dir, "legacy", true, "LS_C1849490_0123456789abcdef0123", "LS_C1849490_0123456789abcdef0123");
    let (new_sch, new_pcb) = total_named(&dir, "new", false, "SN6505BQDBVRQ1", "SOT-23-6");
    with_lcsc_part(&new_sch, "C1849490");
    let report = detect(&DetectRequest {
        edited_symbol_path: legacy_sch,
        edited_footprint_path: legacy_pcb,
        baseline_symbol_path: new_sch,
        baseline_footprint_path: new_pcb,
        identities: vec![],
    })
    .unwrap();
    assert_eq!(report.changes.len(), 1, "{:?}", report.changes);
    assert_eq!(report.changes[0].code.as_deref(), Some("C1849490"));
    assert_eq!(report.changes[0].status, "modified");
    std::fs::remove_dir_all(dir).unwrap();
}

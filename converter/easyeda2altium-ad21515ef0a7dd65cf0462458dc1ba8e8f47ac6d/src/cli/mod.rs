pub mod args;

use std::path::{Path, PathBuf};

use clap::Parser;

use altium::{pcb, sch};

use crate::convert::{attach_3d_model, convert_footprint, convert_symbol};
use crate::easyeda::EasyedaApi;
use crate::easyeda::parser::{parse_footprint, parse_symbol};
use crate::error::{Error, Result};

pub use args::Args;

pub async fn run() -> Result<()> {
    let args = Args::parse();
    args.validate()?;

    if let Some(request)=&args.merge_libraries {
        let output=args.output.as_deref().ok_or_else(||Error::InvalidArg("--merge-libraries requires --output".into()))?;
        crate::unified_library::run(Path::new(request),Path::new(output))?;
        return Ok(());
    }

    if let Some(request)=&args.detect_library_changes {
        let output=args.output.as_deref().ok_or_else(||Error::InvalidArg("--detect-library-changes requires --output".into()))?;
        crate::override_library::run_detect(Path::new(request),Path::new(output))?;
        return Ok(());
    }

    if let Some(request)=&args.extract_component {
        let output=args.output.as_deref().ok_or_else(||Error::InvalidArg("--extract-component requires --output".into()))?;
        crate::override_library::run_extract(Path::new(request),Path::new(output))?;
        return Ok(());
    }

    if let Some(request)=&args.search_index {
        let output=args.output.as_deref().ok_or_else(||Error::InvalidArg("--search-index requires --output".into()))?;
        crate::local_catalog::run_search(Path::new(request),Path::new(output))?;
        return Ok(());
    }

    if let Some(request) = &args.index_request {
        let output=args.output.as_deref().ok_or_else(||Error::InvalidArg("--index-request requires --output".into()))?;
        crate::local_index::run(Path::new(request),Path::new(output)).await?;
        return Ok(());
    }

    if let Some(code)=&args.describe {
        if !code.starts_with('C') || code.len()<2 || !code[1..].bytes().all(|b|b.is_ascii_digit()) {return Err(Error::InvalidArg("invalid description component code".into()));}
        let output=args.output.as_deref().ok_or_else(||Error::InvalidArg("--describe requires --output".into()))?;
        let api=EasyedaApi::with_options(args.use_cache,args.cache_dir.as_deref(),args.refresh_source)?
            .with_input_options(None,args.refresh_description);
        let description=api.get_product_description(code).await.unwrap_or_default();
        std::fs::write(output,serde_json::to_vec(&serde_json::json!({"Description":description,"DescriptionVersion":"product-cn-1","DescriptionSource":api.product_description_source(code).unwrap_or_default()}))?)?;
        return Ok(());
    }
    if let Some(code)=&args.preview_geometry {
        let output=args.output.as_deref().ok_or_else(||Error::InvalidArg("--preview-geometry requires --output".into()))?;
        let api=EasyedaApi::with_options(args.use_cache,args.cache_dir.as_deref(),args.refresh_source)?
            .with_input_options(args.cad_source.as_deref(),args.refresh_description);
        crate::preview::run(code,Path::new(output),&api).await?;
        return Ok(());
    }
    let mut want_symbol = args.symbol;
    let mut want_footprint = args.footprint;
    let mut want_3d = args.three_d;
    if args.full {
        want_symbol = true;
        want_footprint = true;
        want_3d = true;
    }
    if !want_symbol && !want_footprint && !want_3d {
        return Err(Error::InvalidArg(
            "specify at least one of --symbol / --footprint / --3d / --full".into(),
        ));
    }

    let appearance = args.appearance.as_deref().map(crate::convert::appearance::Appearance::load).transpose()?;
    let custom_fields = args.parsed_custom_fields()?;
    let api = EasyedaApi::with_options(args.use_cache,args.cache_dir.as_deref(),args.refresh_source)?
        .with_input_options(args.cad_source.as_deref(),args.refresh_description);

    let output = args.output.as_deref().map(PathBuf::from).unwrap_or_else(|| {
        let dir = dirs_home()
            .unwrap_or_else(|| PathBuf::from("."))
            .join("Documents/easyeda2altium");
        std::fs::create_dir_all(&dir).ok();
        dir.join("easyeda2altium")
    });

    let schlib_path = output.with_extension("SchLib");
    let pcblib_path = output.with_extension("PcbLib");

    if want_symbol {
        ensure_overwrite_ok(&schlib_path, args.overwrite)?;
    }
    if want_footprint || want_3d {
        ensure_overwrite_ok(&pcblib_path, args.overwrite)?;
    }

    let mut sch_library = sch::Library::default();
    let mut pcb_library = pcb::Library::default();
    populate_pcb_library_defaults(&mut pcb_library);

    for lcsc_id in &args.lcsc_id {
        eprintln!("[easyeda2altium] fetching {}", lcsc_id);
        let cad=api.get_cad_data(lcsc_id).await?;
        let product_description=api.cached_product_description(lcsc_id);
        let returned_id = cad.get("lcsc").and_then(|value| value.get("number")).and_then(|value| value.as_str()).unwrap_or_default();
        if !returned_id.eq_ignore_ascii_case(lcsc_id) {
            return Err(Error::Api(format!("requested {}, response identified as {:?}; refusing to substitute a different or unidentified component", lcsc_id, returned_id)));
        }

        if want_symbol {
            let mut ee = parse_symbol(&cad)?;
            if args.strip_chinese {
                strip_chinese_symbol(&mut ee);
            }
            // Verified product description feeds the symbol description
            // (parameter-string attributes still win inside convert_symbol);
            // with neither, convert falls back to brand+model, never empty.
            let mut description_source="https://easyeda.com/".to_string();
            if let Some(text)=&product_description {ee.info.description=text.clone();description_source=api.product_description_source(lcsc_id).unwrap_or_default();}
            // Passive c_para often has only Value+package and no tolerance/
            // voltage anywhere; the LCSC product name carries them
            // (`厚膜电阻 10kΩ ±1% 100mW`). Feed it as the description so the
            // Comment middle segment parses from real product data.
            if product_description.is_none() {
                // Metadata fill: parameter-string description + discrete
                // attributes (Tolerance/Voltage Rating/...) from the
                // szlcsc search item; product name only as fallback.
                if let Some((text,attributes))=api.get_szlcsc_metadata(lcsc_id).await {
                    if !text.is_empty() {ee.info.description=text;description_source="https://pro.lceda.cn/api/szlcsc/eda/product/list".to_string();}
                    for (key,value) in attributes {
                        if !ee.info.attributes.iter().any(|(k,_)|k.eq_ignore_ascii_case(&key)) {ee.info.attributes.push((key,value));}
                    }
                }
                if ee.info.description.trim().is_empty() {
                    if let Some(name)=api.get_product_name(lcsc_id).await {ee.info.description=name;description_source="https://pro.lceda.cn/".to_string();}
                }
            }
            let description=crate::convert::naming::symbol_description(&ee.info);
            let metadata = serde_json::json!({"Description": description.chars().take(4000).collect::<String>(),"DescriptionSource":description_source,"DescriptionVersion":if product_description.is_some(){"product-cn-1"}else{"cad"},
                "PackageName": ee.info.package, "ManufacturerPart": ee.info.mpn,
                "SourceFootprintName": cad.pointer("/packageDetail/dataStr/head/c_para/package")
                    .and_then(serde_json::Value::as_str).filter(|name| !name.trim().is_empty())
                    .or_else(|| cad.pointer("/packageDetail/title").and_then(serde_json::Value::as_str))});
            std::fs::write(output.with_extension("metadata.json"), serde_json::to_vec(&metadata)?)?;
            let use_custom_pin_font = args.font.is_some();
            let mut component = convert_symbol(&ee, &custom_fields, use_custom_pin_font);
            if args.footprint_id.is_some() {
                // Pairing token only: the footprint keeps its pure source
                // name, so the symbol link must use that name, not the
                // LS_ identity the plugin passes for pairing validation.
                let source_footprint = cad.pointer("/packageDetail/dataStr/head/c_para/package")
                    .and_then(serde_json::Value::as_str).filter(|name| !name.trim().is_empty())
                    .or_else(|| cad.pointer("/packageDetail/title").and_then(serde_json::Value::as_str))
                    .map(str::trim).filter(|name| !name.is_empty())
                    .unwrap_or(ee.info.package.trim());
                if !source_footprint.is_empty() {
                    component.implementations.retain(|model| model.model_type.as_deref() != Some("PCBLIB"));
                    component.implementations.push(crate::convert::symbol::make_implementation(source_footprint));
                }
            }
            crate::convert::symbol::register_symbol_text_fonts(&mut sch_library, &ee, &mut component, args.font.as_deref());
            if let Some(style) = &appearance { style.apply(&mut sch_library, &ee, &mut component)?; eprintln!("  appearance: applied"); }
            eprintln!("  symbol: {} ({} pins)", component.name, ee.pins.len());
            sch_library.components.push(component);
        }

        if want_footprint || want_3d {
            let mut ee_fp = parse_footprint(&cad)?;
            if args.strip_chinese {
                strip_chinese_footprint(&mut ee_fp);
            }

            // Remove the body unless a usable embedded resource was obtained.
            // Optional model failures must not discard the symbol/footprint pair.
            let source_model = ee_fp.model_3d.take();
            let mut model_status = if source_model.is_some() { "available" } else { "unavailable" };
            if want_3d || args.three_d_cached {
                if let Some(mut model) = source_model {
                    let step = if want_3d {api.get_step(&model.uuid).await} else {Ok(api.cached_step(&model.uuid))};
                    match step {
                        Ok(Some(step_bytes)) => {
                            // Strip the LCEDA/EasyEDA logo before alignment so logo
                            // solids cannot skew the XY/Z bounds (upstream order).
                            // Normalize first (local behaviour) so GBK STEP text
                            // does not make the stripper bail out; attach_3d_model
                            // re-normalizes, which is idempotent. On normalize
                            // failure keep the original bytes: attach reports it.
                            // LIBRARYSEARCH_KEEP_3D_LOGO=1 keeps the original model.
                            let step_bytes = crate::convert::model3d::normalize_step(&step_bytes)
                                .unwrap_or(step_bytes);
                            let step_bytes = if std::env::var_os("LIBRARYSEARCH_KEEP_3D_LOGO").is_some() {
                                step_bytes
                            } else {
                                match crate::convert::strip_easyeda_logos(&step_bytes) {
                                    Some((cleaned, report)) => {
                                        eprintln!(
                                            "  model3d-logo-strip: solids={} merged13={} merged5={} faces={}",
                                            report.removed_solids,
                                            report.removed_merged_13_groups,
                                            report.removed_merged_5_groups,
                                            report.removed_faces
                                        );
                                        cleaned
                                    }
                                    None => step_bytes,
                                }
                            };
                            let xy_aligned = crate::convert::model3d::align_xy_to_projection(&mut model, &step_bytes);
                            if xy_aligned {
                                eprintln!("  model3d-alignment: XY ({:.4}, {:.4}) mm from source outline", model.translation_x_mm, model.translation_y_mm);
                            }
                            // attach_3d_model applies the upstream Z alignment
                            // (align_z_to_surface) and then bakes a negative
                            // standoff into the geometry.
                            let _ = xy_aligned;
                            match attach_3d_model(&mut pcb_library, &mut model, step_bytes) {
                                Ok(()) => { ee_fp.model_3d = Some(model); model_status = "embedded"; }
                                Err(error) => {
                                    model_status = "invalid";
                                    eprintln!("  model3d-detail: {}", error);
                                }
                            }
                        }
                        Ok(None) => {if want_3d {model_status="unavailable";}}
                        Err(error) => {
                            model_status = "download-failed";
                            eprintln!("  model3d-detail: {}", error);
                        }
                    }
                }
            }
            eprintln!("  model3d: {}", model_status);
            let mut component = convert_footprint(&ee_fp)?;
            if let Some(identity) = &args.footprint_id {
                // Identity is a pairing token for the plugin; the footprint
                // name stays the pure source name (e.g. R0805).
                eprintln!("  footprint-identity: {}", identity);
            }
            let footprint_name = component.name.clone();
            pcb_library.components.push(component);
            eprintln!(
                "  footprint: {} ({} pads)",
                footprint_name,
                ee_fp.pads.len()
            );
        }
    }

    if want_symbol {
        sch_library.font_override = args.font.clone();
        sch_library.write(&schlib_path).await?;
        eprintln!("[easyeda2altium] wrote {}", schlib_path.display());
    }
    if want_footprint || want_3d {
        if let Some(font) = args.font.as_deref() {
            pcb_library.set_text_font(font);
        }
        pcb_library.write(&pcblib_path).await?;
        eprintln!("[easyeda2altium] wrote {}", pcblib_path.display());
    }
    Ok(())
}

fn ensure_overwrite_ok(path: &Path, overwrite: bool) -> Result<()> {
    if path.exists() && !overwrite {
        return Err(Error::AlreadyExists(path.display().to_string()));
    }
    Ok(())
}

fn dirs_home() -> Option<PathBuf> {
    std::env::var_os("HOME").map(PathBuf::from)
}

/// Strip CJK ideographs (and any wrapping ASCII parentheses + adjacent
/// whitespace) from a string. Mirrors the regex `\(?[CJK]+\)?` used by
/// `--strip-chinese`. Whitespace runs left over after the strip are
/// collapsed and the result is trimmed.
///
/// Examples:
/// - `Raspberry Pi(树莓派)` → `Raspberry Pi`
/// - `树莓派 RP2040` → `RP2040`
/// - `Foo (bar)` → `Foo (bar)` (parens preserved when contents aren't CJK)
fn strip_cjk(input: &str) -> String {
    if input.is_empty() {
        return String::new();
    }
    let chars: Vec<char> = input.chars().collect();
    let mut out = String::with_capacity(input.len());
    let mut i = 0;
    while i < chars.len() {
        let c = chars[i];
        if c == '(' || c == '（' {
            let mut j = i + 1;
            let mut saw_cjk = false;
            while j < chars.len() && is_cjk(chars[j]) {
                saw_cjk = true;
                j += 1;
            }
            if saw_cjk && j < chars.len() && (chars[j] == ')' || chars[j] == '）') {
                i = j + 1;
                continue;
            }
        }
        if is_cjk(c) {
            while i < chars.len() && is_cjk(chars[i]) {
                i += 1;
            }
            continue;
        }
        out.push(c);
        i += 1;
    }
    let mut collapsed = String::with_capacity(out.len());
    let mut prev_ws = false;
    for c in out.chars() {
        if c.is_whitespace() {
            if !prev_ws {
                collapsed.push(' ');
            }
            prev_ws = true;
        } else {
            collapsed.push(c);
            prev_ws = false;
        }
    }
    collapsed.trim().to_string()
}

fn is_cjk(c: char) -> bool {
    let u = c as u32;
    (0x3400..=0x4DBF).contains(&u) || (0x4E00..=0x9FFF).contains(&u)
}

fn strip_chinese_symbol(ee: &mut crate::easyeda::types::EeSymbol) {
    strip_chinese_symbol_info(&mut ee.info);
    for sub in &mut ee.sub_symbols {
        strip_chinese_symbol_info(&mut sub.info);
    }
}

fn strip_chinese_symbol_info(info: &mut crate::easyeda::types::EeSymbolInfo) {
    info.name = strip_cjk(&info.name);
    info.manufacturer = strip_cjk(&info.manufacturer);
    info.mpn = strip_cjk(&info.mpn);
    info.description = strip_cjk(&info.description);
    info.keywords = strip_cjk(&info.keywords);
    info.package = strip_cjk(&info.package);
}

fn strip_chinese_footprint(fp: &mut crate::easyeda::types::EeFootprint) {
    fp.info.name = strip_cjk(&fp.info.name);
    fp.info.manufacturer = strip_cjk(&fp.info.manufacturer);
    fp.info.mpn = strip_cjk(&fp.info.mpn);
    fp.info.description = strip_cjk(&fp.info.description);
}


pub(crate) fn populate_pcb_library_defaults(library: &mut pcb::Library) {
    crate::body_layers::configure(library);
    if library.unique_id.is_empty() {
        library.unique_id = "AAAAAAAA".to_string();
    }
}



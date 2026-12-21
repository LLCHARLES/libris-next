//! Writer for `.SchLib` and `.SchDoc` files.

use std::collections::BTreeMap;
use std::io::{Cursor, Seek, Write};
use std::path::Path;

use tokio::io::AsyncWrite;

use super::binary::{coord_to_dxp_frac, write_compressed_storage};
use super::codec;
use super::component::{Component, RawRecord};
use super::document::Document;
use super::library::Library;
use super::primitives::{Ellipse, Pie, Pin, Polygon, Polyline, Rectangle, RoundedRectangle};
use crate::binary::BinaryWriter as BlockWriter;
use crate::compound::CompoundFile;
use crate::error::Result;
use crate::parameter::ParameterMap;

struct BinaryWriter<W> {
    blocks: BlockWriter<W>,
    record_index: i32,
    index_base: i32,
}

impl<W: Write + Seek> BinaryWriter<W> {
    fn new(inner: W) -> Self {
        Self { blocks: BlockWriter::new(inner), record_index: 0, index_base: 0 }
    }
}

impl<W> std::ops::Deref for BinaryWriter<W> {
    type Target = BlockWriter<W>;
    fn deref(&self) -> &Self::Target { &self.blocks }
}

impl<W> std::ops::DerefMut for BinaryWriter<W> {
    fn deref_mut(&mut self) -> &mut Self::Target { &mut self.blocks }
}

// Library writer

impl Library {
    /// Serialise to a `.SchLib` byte buffer.
    pub fn to_bytes(&self) -> Result<Vec<u8>> {
        let mut cf = CompoundFile::create()?;

        // Resolve a storage section key for each component, honoring any
        // explicit overrides in `self.section_keys` and otherwise deriving
        // one from the component name (sanitizing illegal OLE / Altium chars).
        let mut effective_section_keys: BTreeMap<String, String> = self.section_keys.clone();
        for component in &self.components {
            if effective_section_keys.contains_key(&component.name) {
                continue;
            }
            let derived = section_key_from_name(&component.name);
            if derived != component.name {
                effective_section_keys.insert(component.name.clone(), derived);
            }
        }

        write_file_header(&mut cf, self)?;
        if !effective_section_keys.is_empty() {
            write_section_keys(&mut cf, &effective_section_keys)?;
        }

        for component in &self.components {
            let section_key = effective_section_keys
                .get(&component.name)
                .cloned()
                .unwrap_or_else(|| component.name.clone());
            write_component(&mut cf, component, &section_key)?;
        }

        write_storage_stream(&mut cf, self)?;

        for (path, data) in &self.additional_root_streams {
            cf.write_stream(path, data)?;
        }

        cf.into_bytes()
    }

    pub async fn write(&self, path: impl AsRef<Path>) -> Result<()> {
        let bytes = self.to_bytes()?;
        tokio::fs::write(path, bytes).await?;
        Ok(())
    }

    pub async fn write_async<W>(&self, mut writer: W) -> Result<()>
    where
        W: AsyncWrite + Unpin,
    {
        use tokio::io::AsyncWriteExt;
        let bytes = self.to_bytes()?;
        writer.write_all(&bytes).await?;
        writer.flush().await?;
        Ok(())
    }
}

fn section_key_from_name(name: &str) -> String {
    // OLE compound files and Altium itself reject several characters in
    // storage stream names. Replace any of `/ \ : ! * ? " < > |` with `_`
    // before truncating to the 31-char OLE limit, and trim trailing whitespace
    // because SectionKeys parameter parsing trims trailing spaces on values.
    let sanitized: String = name
        .chars()
        .map(|c| match c {
            '/' | '\\' | ':' | '!' | '*' | '?' | '"' | '<' | '>' | '|' => '_',
            _ => c,
        })
        .collect();
    let truncated: String = if sanitized.chars().count() > 31 {
        sanitized.chars().take(31).collect()
    } else {
        sanitized
    };
    let trimmed = truncated.trim_end_matches([' ', '\t', '\r', '\n']);
    if trimmed.is_empty() {
        "Component".to_string()
    } else {
        trimmed.to_string()
    }
}

fn write_file_header(cf: &mut CompoundFile, library: &Library) -> Result<()> {
    let mut buf = Cursor::new(Vec::<u8>::new());
    let mut bw = BinaryWriter::new(&mut buf);

    let mut params = ParameterMap::new();
    populate_default_file_header(&mut params, library);
    for (k, v) in &library.file_header_parameters {
        params.insert(k, v.clone());
    }
    write_c_string_param_block(&mut bw, &params)?;

    if params.get("COMPCOUNT").is_none() {
        bw.write_u32(library.components.len() as u32)?;
        for component in &library.components {
            bw.write_pascal_string_block(&component.name)?;
        }
    }

    cf.write_stream("FileHeader", &buf.into_inner())?;
    Ok(())
}

fn populate_default_file_header(params: &mut ParameterMap, library: &Library) {
    params.insert(
        "HEADER",
        "Protel for Windows - Schematic Library Editor Binary File Version 5.0",
    );
    params.insert("Weight", (library.components.len() as i32 + 1).to_string());
    params.insert("MinorVersion", "9");
    params.insert("UniqueID", "AAAAAAAA");

    if let Some(custom) = &library.font_override {
        params.insert("FontIdCount", "3");
        params.insert("Size1", "10");
        params.insert("FontName1", "Times New Roman");
        params.insert("Size2", "10");
        params.insert("FontName2", custom.clone());
        params.insert("Size3", "10");
        params.insert("Rotation3", "90");
        params.insert("FontName3", custom.clone());
    } else {
        params.insert("FontIdCount", "1");
        params.insert("Size1", "10");
        params.insert("FontName1", "Times New Roman");
    }

    params.insert("UseMBCS", "T");
    params.insert("IsBOC", "T");
    params.insert("SheetStyle", "9");
    params.insert("BorderOn", "T");
    params.insert("SheetNumberSpaceSize", "12");
    params.insert("AreaColor", "16317695");
    params.insert("SnapGridOn", "T");
    params.insert("SnapGridSize", "10");
    params.insert("VisibleGridOn", "T");
    params.insert("VisibleGridSize", "10");
    params.insert("CustomX", "18000");
    params.insert("CustomY", "18000");
    params.insert("UseCustomSheet", "T");
    params.insert("ReferenceZonesOn", "T");
    params.insert("Display_Unit", "0");

    params.insert("CompCount", library.components.len().to_string());
    for (i, component) in library.components.iter().enumerate() {
        params.insert(format!("LibRef{i}").as_str(), component.name.clone());
        if let Some(desc) = &component.description {
            params.insert(format!("CompDescr{i}").as_str(), desc.clone());
        }
        let parts = component.part_count.max(1) + 1;
        params.insert(format!("PartCount{i}").as_str(), parts.to_string());
    }
}

fn write_section_keys(
    cf: &mut CompoundFile,
    section_keys: &BTreeMap<String, String>,
) -> Result<()> {
    let mut buf = Cursor::new(Vec::<u8>::new());
    let mut bw = BinaryWriter::new(&mut buf);
    let mut params = ParameterMap::new();
    params.insert("KEYCOUNT", section_keys.len().to_string());
    for (i, (libref, key)) in section_keys.iter().enumerate() {
        params.insert(format!("LIBREF{i}").as_str(), libref.clone());
        params.insert(format!("SECTIONKEY{i}").as_str(), key.clone());
    }
    write_c_string_param_block(&mut bw, &params)?;
    cf.write_stream("SectionKeys", &buf.into_inner())?;
    Ok(())
}

fn write_component(cf: &mut CompoundFile, component: &Component, section_key: &str) -> Result<()> {
    cf.create_storage(section_key)?;

    let mut buf = Cursor::new(Vec::<u8>::new());
    let mut bw = BinaryWriter::new(&mut buf);

    write_component_records(&mut bw, component)?;

    cf.write_stream(format!("{section_key}/Data"), &buf.into_inner())?;

    // Auxiliary streams from typed pins.
    if let Some(pin_frac) = build_pin_frac(&component.pins)? {
        cf.write_stream(format!("{section_key}/PinFrac"), &pin_frac)?;
    }
    if let Some(pin_lw) = build_pin_symbol_line_width(&component.pins)? {
        cf.write_stream(format!("{section_key}/PinSymbolLineWidth"), &pin_lw)?;
    }
    if let Some(pin_text) = build_pin_text_data(&component.pins)? {
        cf.write_stream(format!("{section_key}/PinTextData"), &pin_text)?;
    }

    for (name, data) in &component.additional_streams {
        cf.write_stream(format!("{section_key}/{name}"), data)?;
    }
    Ok(())
}

fn write_component_records<W: Write + Seek>(
    bw: &mut BinaryWriter<W>,
    component: &Component,
) -> Result<()> {
    // RECORD=1 (Component) goes first.
    let component_index = bw.record_index;
    bw.index_base = component_index + 1;
    let mut params = ParameterMap::new();
    params.insert("RECORD", "1");
    codec::component_to_record_params(component, &mut params);
    emit_param_record(bw, &params)?;

    // local.58 (Sato): exactly two layers per body rectangle -- the
    // fill rectangle and one unfilled border above it (a closed
    // polyline for straight rectangles; a transparent stroke-only
    // copy for rounded ones, preserving the corners).
    // local.54-57 re-emitted a border
    // copy of every rectangle on every write, so each unified-library
    // rewrite doubled the boxes (Sato saw four) and the border still
    // did not cover the pins. Border copies and duplicate boxes from
    // earlier writes are recognised and collapsed here, making the
    // write idempotent: fill + border, however often rewritten.
    let layers = body_layers(component);
    // local.60 (Sato): "凡是你要填充的都先画再画引脚最后再用线
    // 画一个边框或者用无填充的多边形" -- filled shapes first,
    // then pins, then lines / unfilled outlines last. local.59
    // wrote pins first and every graphic after them, so the chip
    // body fill covered the pin names (RT9013 screenshot). Now:
    // 1) every filled graphic (is_filled and not transparent --
    //    body rectangle/rounded rectangle, diode/MOSFET polygon,
    //    filled ellipse/pie) is written before the pins, so pin
    //    names/numbers render above the fill;
    // 2) the binary Pin records follow (original length and
    //    connection points unchanged);
    // 3) originally unfilled graphics (lines, polylines, arcs,
    //    beziers, unfilled shapes) are written after the pins so
    //    their strokes cover the pin lines, and filled
    //    polygon/ellipse/pie shapes additionally get an unfilled
    //    outline copy in the closing segment (below, before the
    //    border) for the same reason. The body border polyline
    //    still closes the record stream last (local.58 two
    //    layers, no extra boxes). IndexInSheet follows this
    //    record-stream order throughout.
    macro_rules! emit_filled {
        ($items:expr, $record:expr, $codec:path) => {
            for item in $items.iter().filter(|i| i.is_filled && !i.is_transparent) {
                let mut p = ParameterMap::new();
                p.insert("RECORD", $record);
                $codec(item, &mut p);
                emit_param_record(bw, &p)?;
            }
        };
    }
    macro_rules! emit_unfilled {
        ($items:expr, $record:expr, $codec:path) => {
            for item in $items.iter().filter(|i| !(i.is_filled && !i.is_transparent)) {
                let mut p = ParameterMap::new();
                p.insert("RECORD", $record);
                $codec(item, &mut p);
                emit_param_record(bw, &p)?;
            }
        };
    }
    macro_rules! emit_all {
        ($items:expr, $record:expr, $codec:path) => {
            for item in $items.iter() {
                let mut p = ParameterMap::new();
                p.insert("RECORD", $record);
                $codec(item, &mut p);
                emit_param_record(bw, &p)?;
            }
        };
    }
    // 1) Filled graphics first, under the pins.
    emit_filled!(layers.base_rectangles, "14", codec::rectangle_to_params);
    emit_filled!(layers.base_polygons, "7", codec::polygon_to_params);
    emit_filled!(layers.base_ellipses, "8", codec::ellipse_to_params);
    emit_filled!(layers.base_pies, "9", codec::pie_to_params);
    emit_filled!(layers.base_rounded, "10", codec::rounded_rectangle_to_params);
    // 2) Pins. Binary records (flag 0x01); per-pin font/color
    // overrides are carried in the sibling PinTextData stream.
    for pin in &component.pins {
        let mut p = ParameterMap::new();
        p.insert("RECORD", "2");
        codec::pin_to_params(pin, &mut p);
        let body = super::binary::encode_binary_pin(&p);
        bw.write_block_with_flags(0x01, |w| {
            w.write_bytes(&body)?;
            Ok(())
        })?;
        bw.record_index += 1;
    }
    // 3) Unfilled graphics after the pins, strokes over pin lines.
    emit_unfilled!(layers.base_rectangles, "14", codec::rectangle_to_params);
    emit_all!(component.beziers, "5", codec::bezier_to_params);
    emit_unfilled!(layers.base_polygons, "7", codec::polygon_to_params);
    emit_all!(layers.other_polylines, "6", codec::polyline_to_params);
    emit_unfilled!(layers.base_ellipses, "8", codec::ellipse_to_params);
    emit_unfilled!(layers.base_pies, "9", codec::pie_to_params);
    emit_unfilled!(layers.base_rounded, "10", codec::rounded_rectangle_to_params);
    emit_all!(component.elliptical_arcs, "11", codec::elliptical_arc_to_params);
    emit_all!(component.arcs, "12", codec::arc_to_params);
    emit_all!(component.lines, "13", codec::line_to_params);

    for sym in &component.symbols {
        let mut p = ParameterMap::new();
        p.insert("RECORD", "3");
        codec::symbol_to_params(sym, &mut p);
        emit_param_record(bw, &p)?;
    }
    for label in &component.labels {
        let mut p = ParameterMap::new();
        p.insert("RECORD", "4");
        codec::label_to_params(label, &mut p);
        emit_param_record(bw, &p)?;
    }
    for po in &component.power_objects {
        let mut p = ParameterMap::new();
        p.insert("RECORD", "17");
        codec::power_object_to_params(po, &mut p);
        emit_param_record(bw, &p)?;
    }
    for nl in &component.net_labels {
        let mut p = ParameterMap::new();
        p.insert("RECORD", "25");
        codec::net_label_to_params(nl, &mut p);
        emit_param_record(bw, &p)?;
    }
    for w in &component.wires {
        let mut p = ParameterMap::new();
        p.insert("RECORD", "27");
        codec::wire_to_params(w, &mut p);
        emit_param_record(bw, &p)?;
    }
    for tf in &component.text_frames {
        let mut p = ParameterMap::new();
        p.insert("RECORD", "28");
        codec::text_frame_to_params(tf, &mut p);
        emit_param_record(bw, &p)?;
    }
    for j in &component.junctions {
        let mut p = ParameterMap::new();
        p.insert("RECORD", "29");
        codec::junction_to_params(j, &mut p);
        emit_param_record(bw, &p)?;
    }
    for img in &component.images {
        let mut p = ParameterMap::new();
        p.insert("RECORD", "30");
        codec::image_to_params(img, &mut p);
        emit_param_record(bw, &p)?;
    }
    for param in &component.parameters {
        let mut p = ParameterMap::new();
        // Real Altium emits the canonical Designator parameter as a typed
        // RECORD=34 record (matching SchRecordType::Designator). All other
        // parameters use RECORD=41. The byte layout is identical, so we just
        // pick the right header tag and route through the same codec.
        let record_id = if param.name.eq_ignore_ascii_case("Designator") {
            "34"
        } else {
            "41"
        };
        p.insert("RECORD", record_id);
        codec::parameter_to_params(param, &mut p);
        emit_param_record(bw, &p)?;
    }

    // Implementation hierarchy: ImplementationList → Implementation* →
    //   MapDefinerList → MapDefiner* → ImplementationParameters
    if !component.implementations.is_empty() {
        let list_index = bw.record_index;
        let mut p = ParameterMap::new();
        p.insert("RECORD", "44");
        p.insert("OWNERINDEX", component_index.to_string());
        emit_param_record(bw, &p)?;
        for impl_ in &component.implementations {
            let implementation_index = bw.record_index;
            let mut p = ParameterMap::new();
            codec::implementation_to_params(impl_, &mut p);
            p.insert("OWNERINDEX", list_index.to_string());
            p.insert("INDEXINSHEET", "-1");
            emit_param_record(bw, &p)?;
            let map_list_index = bw.record_index;
            let mut p = ParameterMap::new();
            p.insert("RECORD", "46");
            p.insert("OWNERINDEX", implementation_index.to_string());
            emit_param_record(bw, &p)?;
            for map in &impl_.map_definers {
                let mut p = ParameterMap::new();
                codec::map_definer_to_params(map, &mut p);
                p.insert("OWNERINDEX", map_list_index.to_string());
                emit_param_record(bw, &p)?;
            }
            let mut p = ParameterMap::new();
            p.insert("RECORD", "48");
            p.insert("OWNERINDEX", implementation_index.to_string());
            emit_param_record(bw, &p)?;
        }
    }

    // Replay any unrecognised raw records.
    for record in &component.raw_records {
        emit_raw_record(bw, record)?;
    }

    // local.60 (Sato): unfilled outline copies of the filled
    // polygon/ellipse/pie shapes, in the closing segment after
    // the pins, so their strokes cover the pin lines while the
    // fill itself stays under the pin names. Recognised and
    // collapsed on rewrite (body_layers), never doubling.
    emit_all!(layers.outline_polygons, "7", codec::polygon_to_params);
    emit_all!(layers.outline_ellipses, "8", codec::ellipse_to_params);
    emit_all!(layers.outline_pies, "9", codec::pie_to_params);
    // local.58 (Sato): the border layer is drawn LAST -- its records
    // close the component record stream, after pins, labels,
    // parameters and implementations, so its IndexInSheet is the
    // highest and nothing drawn later can cover it. It is unfilled
    // (closed polylines around straight rectangles, transparent
    // stroke-only copies of rounded ones), so pin names inside the
    // body stay visible under it.
    for border in &layers.border_polylines {
        let mut p = ParameterMap::new();
        p.insert("RECORD", "6");
        codec::polyline_to_params(border, &mut p);
        emit_param_record(bw, &p)?;
    }
    for border in &layers.border_rounded {
        let mut p = ParameterMap::new();
        p.insert("RECORD", "10");
        codec::rounded_rectangle_to_params(border, &mut p);
        emit_param_record(bw, &p)?;
    }
    Ok(())
}


/// local.58/60 body split: base shapes, one unfilled
/// border per base shape drawn last, everything else
/// unchanged. Recognises and collapses the duplicate boxes earlier
/// writes produced (transparent stroke-only rectangle copies, exact
/// duplicates, repeated border polylines) so rewriting a library --
/// unified-library placement, override adoption -- never grows the
/// box count again.
struct BodyLayers {
    base_rectangles: Vec<Rectangle>,
    base_rounded: Vec<RoundedRectangle>,
    base_polygons: Vec<Polygon>,
    base_ellipses: Vec<Ellipse>,
    base_pies: Vec<Pie>,
    outline_polygons: Vec<Polygon>,
    outline_ellipses: Vec<Ellipse>,
    outline_pies: Vec<Pie>,
    border_polylines: Vec<Polyline>,
    border_rounded: Vec<RoundedRectangle>,
    other_polylines: Vec<Polyline>,
}

fn rect_corners(rect: &Rectangle) -> [(i32, i32); 4] {
    let (x0, x1) = (rect.corner1.x.0.min(rect.corner2.x.0), rect.corner1.x.0.max(rect.corner2.x.0));
    let (y0, y1) = (rect.corner1.y.0.min(rect.corner2.y.0), rect.corner1.y.0.max(rect.corner2.y.0));
    [(x0, y0), (x1, y0), (x1, y1), (x0, y1)]
}

fn same_rect_geometry(a: &Rectangle, b: &Rectangle) -> bool {
    a.common.owner_part_id == b.common.owner_part_id && rect_corners(a) == rect_corners(b)
}

fn same_rounded_geometry(a: &RoundedRectangle, b: &RoundedRectangle) -> bool {
    a.common.owner_part_id == b.common.owner_part_id
        && a.corner1 == b.corner1 && a.corner2 == b.corner2
        && a.corner_radius_x == b.corner_radius_x
        && a.corner_radius_y == b.corner_radius_y
}

/// A closed polyline tracing a rectangle's perimeter (any starting
/// corner, either direction) is that rectangle's border layer.
fn is_border_polyline(poly: &Polyline, rect: &Rectangle) -> bool {
    if poly.common.owner_part_id != rect.common.owner_part_id
        || poly.vertices.len() != 5
        || poly.vertices.first() != poly.vertices.last() {
        return false;
    }
    let corners = rect_corners(rect);
    let pts: Vec<(i32, i32)> = poly.vertices[..4].iter().map(|v| (v.x.0, v.y.0)).collect();
    (0..4).any(|start| {
        (0..4).all(|i| pts[i] == corners[(start + i) % 4])
            || (0..4).all(|i| pts[i] == corners[(start + 4 - i) % 4])
    })
}

fn border_polyline(rect: &Rectangle) -> Polyline {
    use crate::coord::CoordPoint;
    let corners = rect_corners(rect);
    let mut vertices: Vec<CoordPoint> = corners.iter()
        .map(|&(x, y)| CoordPoint::new(crate::coord::Coord(x), crate::coord::Coord(y)))
        .collect();
    vertices.push(vertices[0]);
    Polyline {
        vertices,
        line_width: super::binary::line_width_to_index(rect.line_width),
        color: rect.color,
        line_style: rect.line_style,
        common: rect.common.clone(),
        ..Default::default()
    }
}

fn body_layers(component: &Component) -> BodyLayers {
    // Base rectangles: drop transparent unfilled copies of another
    // rectangle (the local.54-57 border copies, however many a
    // rewrite chain accumulated) and exact duplicates. A lone
    // transparent rectangle with no matching base is a real shape
    // and stays.
    let mut base_rectangles: Vec<Rectangle> = Vec::new();
    for rect in &component.rectangles {
        let is_border_copy = rect.is_transparent && !rect.is_filled
            && component.rectangles.iter().any(|other| {
                !(other.is_transparent && !other.is_filled)
                    && same_rect_geometry(other, rect)
            });
        if is_border_copy || base_rectangles.iter().any(|kept| kept == rect) {
            continue;
        }
        base_rectangles.push(rect.clone());
    }
    let mut base_rounded: Vec<RoundedRectangle> = Vec::new();
    for rect in &component.rounded_rectangles {
        let is_border_copy = rect.is_transparent && !rect.is_filled
            && component.rounded_rectangles.iter().any(|other| {
                !(other.is_transparent && !other.is_filled)
                    && same_rounded_geometry(other, rect)
            });
        if is_border_copy || base_rounded.iter().any(|kept| kept == rect) {
            continue;
        }
        base_rounded.push(rect.clone());
    }
    // One border per base rectangle: reuse an existing perimeter
    // polyline when present (rewrites stay byte-stable in count),
    // otherwise draw it from the rectangle's own color and width.
    let mut border_polylines: Vec<Polyline> = Vec::new();
    let mut used = vec![false; component.polylines.len()];
    for rect in &base_rectangles {
        let existing = component.polylines.iter().enumerate()
            .find(|(i, poly)| !used[*i] && is_border_polyline(poly, rect));
        match existing {
            Some((i, poly)) => {
                used[i] = true;
                // Refresh color/width from the base rectangle so an
                // appearance change recolours both layers together.
                let mut border = poly.clone();
                border.color = rect.color;
                border.line_width = super::binary::line_width_to_index(rect.line_width);
                border.line_style = rect.line_style;
                border_polylines.push(border);
            }
            None => border_polylines.push(border_polyline(rect)),
        }
    }
    // Leftover perimeter polylines of a base rectangle are duplicate
    // borders from an earlier write; drop them, keep all other
    // polylines with the other graphics after the pins.
    let other_polylines: Vec<Polyline> = component.polylines.iter().enumerate()
        .filter(|(i, poly)| !used[*i]
            && !base_rectangles.iter().any(|rect| is_border_polyline(poly, rect)))
        .map(|(_, poly)| poly.clone())
        .collect();
    let border_rounded: Vec<RoundedRectangle> = base_rounded.iter().map(|rect| {
        let mut border = rect.clone();
        border.is_transparent = true;
        border.is_filled = false;
        border
    }).collect();
    // local.60: filled polygon/ellipse/pie shapes get one
    // unfilled outline copy in the closing segment. A transparent
    // unfilled copy of a filled shape read back from an earlier
    // write is that outline copy, however many a rewrite chain
    // accumulated: drop them all and regenerate exactly one, so
    // rewriting never doubles the outlines. A lone transparent
    // shape with no filled twin is a real shape and stays.
    let mut base_polygons: Vec<Polygon> = Vec::new();
    for poly in &component.polygons {
        let is_outline_copy = poly.is_transparent && !poly.is_filled
            && component.polygons.iter().any(|other| {
                other.is_filled && !other.is_transparent
                    && other.common.owner_part_id == poly.common.owner_part_id
                    && other.vertices == poly.vertices
            });
        if is_outline_copy || base_polygons.iter().any(|kept| kept == poly) {
            continue;
        }
        base_polygons.push(poly.clone());
    }
    let outline_polygons: Vec<Polygon> = base_polygons.iter()
        .filter(|poly| poly.is_filled && !poly.is_transparent)
        .map(|poly| {
            let mut outline = poly.clone();
            outline.is_transparent = true;
            outline.is_filled = false;
            outline
        }).collect();
    let mut base_ellipses: Vec<Ellipse> = Vec::new();
    for ellipse in &component.ellipses {
        let is_outline_copy = ellipse.is_transparent && !ellipse.is_filled
            && component.ellipses.iter().any(|other| {
                other.is_filled && !other.is_transparent
                    && other.common.owner_part_id == ellipse.common.owner_part_id
                    && other.center == ellipse.center
                    && other.radius_x == ellipse.radius_x
                    && other.radius_y == ellipse.radius_y
            });
        if is_outline_copy || base_ellipses.iter().any(|kept| kept == ellipse) {
            continue;
        }
        base_ellipses.push(ellipse.clone());
    }
    let outline_ellipses: Vec<Ellipse> = base_ellipses.iter()
        .filter(|ellipse| ellipse.is_filled && !ellipse.is_transparent)
        .map(|ellipse| {
            let mut outline = ellipse.clone();
            outline.is_transparent = true;
            outline.is_filled = false;
            outline
        }).collect();
    let mut base_pies: Vec<Pie> = Vec::new();
    for pie in &component.pies {
        let is_outline_copy = pie.is_transparent && !pie.is_filled
            && component.pies.iter().any(|other| {
                other.is_filled && !other.is_transparent
                    && other.common.owner_part_id == pie.common.owner_part_id
                    && other.center == pie.center
                    && other.radius == pie.radius
                    && other.start_angle == pie.start_angle
                    && other.end_angle == pie.end_angle
            });
        if is_outline_copy || base_pies.iter().any(|kept| kept == pie) {
            continue;
        }
        base_pies.push(pie.clone());
    }
    let outline_pies: Vec<Pie> = base_pies.iter()
        .filter(|pie| pie.is_filled && !pie.is_transparent)
        .map(|pie| {
            let mut outline = pie.clone();
            outline.is_transparent = true;
            outline.is_filled = false;
            outline
        }).collect();
    BodyLayers {
        base_rectangles, base_rounded, base_polygons, base_ellipses,
        base_pies, outline_polygons, outline_ellipses, outline_pies,
        border_polylines, border_rounded, other_polylines,
    }
}

fn emit_param_record<W: Write + Seek>(
    bw: &mut BinaryWriter<W>,
    params: &ParameterMap,
) -> Result<()> {
    // local.57-60: IndexInSheet is the draw order and follows record
    // stream order; filled graphics are written before the pins
    // (lower index, pin names above the fill), binary pins occupy
    // a slot each (record_index advances for them too), unfilled
    // graphics and outline copies after the pins render above the
    // pin lines, and the border layer closing the stream renders
    // highest.
    // Always re-stamp: an index read back from
    // an earlier write is stale once boxes are collapsed or pins
    // are added, and must not outrank the border.
    let mut owned;
    let params = match params.get("RECORD") {
        Some(r) if matches!(r, "3"|"4"|"5"|"6"|"7"|"8"|"9"|"10"|"11"|"12"|"13"|"14"|"17"|"25"|"27") => {
            owned = params.clone();
            owned.insert("INDEXINSHEET", (bw.record_index - bw.index_base).to_string());
            &owned
        }
        _ => params,
    };
    bw.write_block_with_flags(0, |w| {
        let mut bytes = Vec::<u8>::new();
        crate::parameter::write_block_bytes(&mut bytes, params, '|');
        w.write_bytes(&bytes)?;
        w.write_u8(0)?;
        Ok(())
    })
    .map(|()| { bw.record_index += 1; })
}

fn emit_raw_record<W: Write + Seek>(bw: &mut BinaryWriter<W>, record: &RawRecord) -> Result<()> {
    bw.write_block_with_flags(record.flag, |w| {
        w.write_bytes(&record.bytes)?;
        Ok(())
    })
    .map(|()| { bw.record_index += 1; })
}

// Auxiliary streams

fn build_pin_frac(pins: &[Pin]) -> Result<Option<Vec<u8>>> {
    let mut entries: Vec<(String, Vec<u8>)> = Vec::new();
    for (i, pin) in pins.iter().enumerate() {
        let (_, fx) = coord_to_dxp_frac(pin.location.x);
        let (_, fy) = coord_to_dxp_frac(pin.location.y);
        let (_, fl) = coord_to_dxp_frac(pin.length);
        if fx == 0 && fy == 0 && fl == 0 {
            continue;
        }
        let mut body = Vec::with_capacity(12);
        body.extend_from_slice(&fx.to_le_bytes());
        body.extend_from_slice(&fy.to_le_bytes());
        body.extend_from_slice(&fl.to_le_bytes());
        entries.push((i.to_string(), body));
    }
    if entries.is_empty() {
        return Ok(None);
    }
    let mut buf = Cursor::new(Vec::<u8>::new());
    let mut bw = BinaryWriter::new(&mut buf);
    let mut header = ParameterMap::new();
    header.insert("HEADER", "PinFrac");
    header.insert("Weight", entries.len().to_string());
    write_compressed_storage(&mut bw, &header, &entries)?;
    Ok(Some(buf.into_inner()))
}

/// Per-pin `PinTextData` stream: two variable-length records per pin (name, then
/// designator) carrying the custom font/color toggles, zlib-compressed.
fn build_pin_text_data(pins: &[Pin]) -> Result<Option<Vec<u8>>> {
    let mut entries: Vec<(String, Vec<u8>)> = Vec::new();
    for (i, pin) in pins.iter().enumerate() {
        let designator_segment =
            pin_text_data_segment(pin.designator_font_mode, pin.designator_custom_font_id, pin.designator_custom_color);
        let name_segment = pin_text_data_segment(pin.name_font_mode, pin.name_custom_font_id, pin.name_custom_color);
        if designator_segment == [0u8] && name_segment == [0u8] {
            continue;
        }
        let mut body = Vec::with_capacity(14);
        body.extend_from_slice(&name_segment);
        body.extend_from_slice(&designator_segment);
        entries.push((i.to_string(), body));
    }
    if entries.is_empty() {
        return Ok(None);
    }
    let mut buf = Cursor::new(Vec::<u8>::new());
    let mut bw = BinaryWriter::new(&mut buf);
    let mut header = ParameterMap::new();
    header.insert("HEADER", "PinTextData");
    header.insert("Weight", entries.len().to_string());
    write_compressed_storage(&mut bw, &header, &entries)?;
    Ok(Some(buf.into_inner()))
}

fn pin_text_data_segment(font_mode: i32, custom_font_id: i32, color: i32) -> Vec<u8> {
    if font_mode == 0 || custom_font_id == 0 {
        return vec![0u8];
    }
    let font = (custom_font_id as u16).to_le_bytes();
    let color = color.to_le_bytes();
    vec![0x10, font[0], font[1], color[0], color[1], color[2], color[3]]
}

fn build_pin_symbol_line_width(pins: &[Pin]) -> Result<Option<Vec<u8>>> {
    let mut entries: Vec<(String, Vec<u8>)> = Vec::new();
    for (i, pin) in pins.iter().enumerate() {
        if pin.symbol_line_width == 0 {
            continue;
        }
        let body = format!("|SYMBOL_LINEWIDTH={}", pin.symbol_line_width);
        let utf16: Vec<u16> = body.encode_utf16().collect();
        let mut body_bytes = Vec::with_capacity(4 + utf16.len() * 2);
        body_bytes.extend_from_slice(&((utf16.len() * 2) as i32).to_le_bytes());
        for u in utf16 {
            body_bytes.extend_from_slice(&u.to_le_bytes());
        }
        entries.push((i.to_string(), body_bytes));
    }
    if entries.is_empty() {
        return Ok(None);
    }
    let mut buf = Cursor::new(Vec::<u8>::new());
    let mut bw = BinaryWriter::new(&mut buf);
    let mut header = ParameterMap::new();
    header.insert("HEADER", "PinSymbolLineWidth");
    header.insert("Weight", entries.len().to_string());
    write_compressed_storage(&mut bw, &header, &entries)?;
    Ok(Some(buf.into_inner()))
}

fn write_storage_stream(cf: &mut CompoundFile, library: &Library) -> Result<()> {
    // Prefer rebuilding from the per-image byte data; fall back to raw passthrough.
    let mut entries: Vec<(String, Vec<u8>)> = Vec::new();
    let mut idx = 0;
    for component in &library.components {
        for image in &component.images {
            if image.embed_image {
                if let Some(bytes) = &image.image_data {
                    entries.push((idx.to_string(), bytes.clone()));
                    idx += 1;
                }
            }
        }
    }
    if !entries.is_empty() {
        let mut buf = Cursor::new(Vec::<u8>::new());
        let mut bw = BinaryWriter::new(&mut buf);
        let mut header = ParameterMap::new();
        header.insert("HEADER", "Icon storage");
        header.insert("Weight", entries.len().to_string());
        write_compressed_storage(&mut bw, &header, &entries)?;
        cf.write_stream("Storage", &buf.into_inner())?;
        return Ok(());
    }
    if let Some(raw) = &library.raw_storage_stream {
        cf.write_stream("Storage", raw)?;
        return Ok(());
    }

    let mut buf = Cursor::new(Vec::<u8>::new());
    let mut bw = BinaryWriter::new(&mut buf);
    let mut header = ParameterMap::new();
    header.insert("HEADER", "Icon storage");
    write_c_string_param_block(&mut bw, &header)?;
    cf.write_stream("Storage", &buf.into_inner())?;
    Ok(())
}

// Document writer (.SchDoc)

impl Document {
    /// Serialise to a `.SchDoc` byte buffer.
    pub fn to_bytes(&self) -> Result<Vec<u8>> {
        let mut cf = CompoundFile::create()?;

        let mut buf = Cursor::new(Vec::<u8>::new());
        let mut bw = BinaryWriter::new(&mut buf);

        if let Some(header) = &self.header_parameters {
            let mut p = ParameterMap::new();
            for (k, v) in header {
                p.insert(k, v.clone());
            }
            emit_param_record(&mut bw, &p)?;
            bw.record_index = 0;
        }
        if let Some(sheet) = &self.sheet_settings {
            let mut p = ParameterMap::new();
            p.insert("RECORD", "31");
            for (k, v) in sheet {
                p.insert(k, v.clone());
            }
            emit_param_record(&mut bw, &p)?;
        }
        if let Some(template) = &self.template_record {
            let mut p = ParameterMap::new();
            p.insert("RECORD", "39");
            for (k, v) in template {
                p.insert(k, v.clone());
            }
            emit_param_record(&mut bw, &p)?;
        }
        for ann in &self.sheet_name_annotations {
            let mut p = ParameterMap::new();
            p.insert("RECORD", "32");
            for (k, v) in ann {
                p.insert(k, v.clone());
            }
            emit_param_record(&mut bw, &p)?;
        }
        for ann in &self.sheet_filename_annotations {
            let mut p = ParameterMap::new();
            p.insert("RECORD", "33");
            for (k, v) in ann {
                p.insert(k, v.clone());
            }
            emit_param_record(&mut bw, &p)?;
        }

        // Top-level primitives that don't belong to a component.
        for label in &self.labels {
            emit_typed(&mut bw, "4", |p| codec::label_to_params(label, p))?;
        }
        for sym in &self.symbols {
            emit_typed(&mut bw, "3", |p| codec::symbol_to_params(sym, p))?;
        }
        for bz in &self.beziers {
            emit_typed(&mut bw, "5", |p| codec::bezier_to_params(bz, p))?;
        }
        for poly in &self.polylines {
            emit_typed(&mut bw, "6", |p| codec::polyline_to_params(poly, p))?;
        }
        for poly in &self.polygons {
            emit_typed(&mut bw, "7", |p| codec::polygon_to_params(poly, p))?;
        }
        for e in &self.ellipses {
            emit_typed(&mut bw, "8", |p| codec::ellipse_to_params(e, p))?;
        }
        for pie in &self.pies {
            emit_typed(&mut bw, "9", |p| codec::pie_to_params(pie, p))?;
        }
        for r in &self.rounded_rectangles {
            emit_typed(&mut bw, "10", |p| codec::rounded_rectangle_to_params(r, p))?;
        }
        for ea in &self.elliptical_arcs {
            emit_typed(&mut bw, "11", |p| codec::elliptical_arc_to_params(ea, p))?;
        }
        for arc in &self.arcs {
            emit_typed(&mut bw, "12", |p| codec::arc_to_params(arc, p))?;
        }
        for line in &self.lines {
            emit_typed(&mut bw, "13", |p| codec::line_to_params(line, p))?;
        }
        for rect in &self.rectangles {
            emit_typed(&mut bw, "14", |p| codec::rectangle_to_params(rect, p))?;
        }
        for sym in &self.sheet_symbols {
            emit_typed(&mut bw, "15", |p| codec::sheet_symbol_to_params(sym, p))?;
            for entry in &sym.entries {
                emit_typed(&mut bw, "16", |p| codec::sheet_entry_to_params(entry, p))?;
            }
        }
        for po in &self.power_objects {
            emit_typed(&mut bw, "17", |p| codec::power_object_to_params(po, p))?;
        }
        for port in &self.ports {
            emit_typed(&mut bw, "18", |p| codec::port_to_params(port, p))?;
        }
        for n in &self.no_ercs {
            emit_typed(&mut bw, "22", |p| codec::no_erc_to_params(n, p))?;
        }
        for nl in &self.net_labels {
            emit_typed(&mut bw, "25", |p| codec::net_label_to_params(nl, p))?;
        }
        for bus in &self.buses {
            emit_typed(&mut bw, "26", |p| codec::bus_to_params(bus, p))?;
        }
        for w in &self.wires {
            emit_typed(&mut bw, "27", |p| codec::wire_to_params(w, p))?;
        }
        for tf in &self.text_frames {
            emit_typed(&mut bw, "28", |p| codec::text_frame_to_params(tf, p))?;
        }
        for j in &self.junctions {
            emit_typed(&mut bw, "29", |p| codec::junction_to_params(j, p))?;
        }
        for img in &self.images {
            emit_typed(&mut bw, "30", |p| codec::image_to_params(img, p))?;
        }
        for be in &self.bus_entries {
            emit_typed(&mut bw, "37", |p| codec::bus_entry_to_params(be, p))?;
        }
        for param in &self.parameters {
            emit_typed(&mut bw, "41", |p| codec::parameter_to_params(param, p))?;
        }
        for ps in &self.parameter_sets {
            emit_typed(&mut bw, "43", |p| codec::parameter_set_to_params(ps, p))?;
        }
        for b in &self.blankets {
            emit_typed(&mut bw, "225", |p| codec::blanket_to_params(b, p))?;
        }

        // Components and their owned children.
        for component in &self.components {
            write_component_records(&mut bw, component)?;
        }

        // Replay any unhandled raw records last.
        for record in &self.raw_records {
            emit_raw_record(&mut bw, record)?;
        }

        cf.write_stream("FileHeader", &buf.into_inner())?;

        for (path, data) in &self.additional_streams {
            cf.write_stream(path, data)?;
        }

        cf.into_bytes()
    }

    pub async fn write(&self, path: impl AsRef<Path>) -> Result<()> {
        let bytes = self.to_bytes()?;
        tokio::fs::write(path, bytes).await?;
        Ok(())
    }

    pub async fn write_async<W>(&self, mut writer: W) -> Result<()>
    where
        W: AsyncWrite + Unpin,
    {
        use tokio::io::AsyncWriteExt;
        let bytes = self.to_bytes()?;
        writer.write_all(&bytes).await?;
        writer.flush().await?;
        Ok(())
    }
}

fn emit_typed<W, F>(bw: &mut BinaryWriter<W>, record: &str, fill: F) -> Result<()>
where
    W: Write + Seek,
    F: FnOnce(&mut ParameterMap),
{
    let mut params = ParameterMap::new();
    params.insert("RECORD", record);
    fill(&mut params);
    emit_param_record(bw, &params)
}

// Helpers

fn write_c_string_param_block<W: Write + Seek>(
    bw: &mut BinaryWriter<W>,
    params: &ParameterMap,
) -> Result<()> {
    bw.write_block(|w| {
        let mut bytes = Vec::<u8>::new();
        crate::parameter::write_block_bytes(&mut bytes, params, '|');
        w.write_bytes(&bytes)?;
        w.write_u8(0)?;
        Ok(())
    })
}

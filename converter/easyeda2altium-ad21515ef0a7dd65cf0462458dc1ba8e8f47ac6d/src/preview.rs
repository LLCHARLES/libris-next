//! Preview geometry export for the desktop plugin (`--preview-geometry`).
//!
//! Emits one JSON document the panel renders itself (no WebView): symbol and
//! footprint primitives plus a triangle mesh parsed from the EasyEDA OBJ
//! channel. All coordinates are millimeters, Y up, relative to the same
//! origins conversion uses (symbol bbox center snapped to the 5px grid,
//! footprint canvas origin), so the preview matches the placed library.
//! A missing/unfetchable 3D model yields `"Model3d": null`, never an error.

use std::collections::{HashMap, HashSet};

use serde_json::{json, Value};

use crate::easyeda::canvas::{ee_px_to_mm, snap_to_5px_grid};
use crate::easyeda::geometry::path_polylines;
use crate::easyeda::types::*;
use crate::easyeda::EasyedaApi;
use crate::error::{Error, Result};

/// Face cap for the preview mesh; larger models are cluster-decimated and
/// the JSON says so (`Truncated`/`SourceFaceCount`) instead of silently
/// dropping. 60k keeps detailed IC models (e.g. 31k-face SOIC) intact;
/// stride-sampling triangles above a lower cap punched holes in the body
/// and rendered as a translucent ghost.
pub const MAX_PREVIEW_FACES: usize = 60_000;

/// Vertex-clustering decimation: merge vertices sharing a grid cell
/// (centroid representative), drop degenerate/duplicate faces, and grow
/// the cell until the face count fits `cap`. Unlike stride sampling this
/// keeps the surface closed, so the body stays opaque.
fn cluster_decimate(
    vertices: &[[f64; 3]],
    faces: &[[i64; 4]],
    cap: usize,
) -> (Vec<[f64; 3]>, Vec<[i64; 4]>) {
    let mut min = [f64::INFINITY; 3];
    let mut max = [f64::NEG_INFINITY; 3];
    for vertex in vertices {
        for axis in 0..3 {
            min[axis] = min[axis].min(vertex[axis]);
            max[axis] = max[axis].max(vertex[axis]);
        }
    }
    let diag = (0..3).map(|axis| (max[axis] - min[axis]).powi(2)).sum::<f64>().sqrt();
    if !diag.is_finite() || diag <= 0.0 {
        return (vertices.to_vec(), faces.iter().take(cap).copied().collect());
    }
    // Surface face count scales ~1/cell^2; seed near the target density.
    let mut cell = diag / 1024.0 * ((faces.len() as f64 / cap as f64).sqrt()).max(1.0);
    let mut result = (vertices.to_vec(), faces.to_vec());
    for _ in 0..48 {
        let mut clusters: HashMap<(i64, i64, i64), usize> = HashMap::new();
        let mut sums: Vec<[f64; 4]> = Vec::new(); // xyz + count
        let mut remap: Vec<i64> = Vec::with_capacity(vertices.len());
        for vertex in vertices {
            let key = (
                ((vertex[0] - min[0]) / cell).floor() as i64,
                ((vertex[1] - min[1]) / cell).floor() as i64,
                ((vertex[2] - min[2]) / cell).floor() as i64,
            );
            let index = *clusters.entry(key).or_insert_with(|| {
                sums.push([0.0; 4]);
                sums.len() - 1
            });
            let sum = &mut sums[index];
            sum[0] += vertex[0];
            sum[1] += vertex[1];
            sum[2] += vertex[2];
            sum[3] += 1.0;
            remap.push(index as i64);
        }
        let clustered: Vec<[f64; 3]> = sums.iter()
            .map(|sum| [sum[0] / sum[3], sum[1] / sum[3], sum[2] / sum[3]])
            .collect();
        let mut seen: HashSet<([i64; 3], i64)> = HashSet::new();
        let mut kept: Vec<[i64; 4]> = Vec::new();
        for face in faces {
            let mapped = [
                remap[face[0] as usize],
                remap[face[1] as usize],
                remap[face[2] as usize],
            ];
            if mapped[0] == mapped[1] || mapped[1] == mapped[2] || mapped[0] == mapped[2] {
                continue;
            }
            let mut sorted = mapped;
            sorted.sort_unstable();
            if seen.insert((sorted, face[3])) {
                kept.push([mapped[0], mapped[1], mapped[2], face[3]]);
            }
        }
        let count = kept.len();
        result = (clustered, kept);
        if count <= cap {
            break;
        }
        cell *= ((count as f64 / cap as f64).sqrt() * 1.05).max(1.2);
    }
    result
}

fn r4(value: f64) -> f64 {
    if !value.is_finite() { return 0.0; }
    let rounded = (value * 10_000.0).round() / 10_000.0;
    if rounded == 0.0 { 0.0 } else { rounded }
}

/// Source stroke classes (symbol) mirror convert::symbol: 1/2/4 mil.
fn symbol_stroke_mm(width: f64) -> f64 {
    r4(if width.is_finite() && width > 2.0 { 4.0 } else if width > 1.0 { 2.0 } else { 1.0 } * 0.0254)
}

struct Transform { ox: f64, oy: f64 }
impl Transform {
    fn x(&self, px: f64) -> f64 { r4(ee_px_to_mm(px - self.ox)) }
    fn y(&self, py: f64) -> f64 { r4(-ee_px_to_mm(py - self.oy)) }
    fn len(&self, px: f64) -> f64 { r4(ee_px_to_mm(px).abs()) }
    fn point(&self, p: (f64, f64)) -> Value { json!([self.x(p.0), self.y(p.1)]) }
    fn points(&self, pts: &[(f64, f64)]) -> Value {
        Value::Array(pts.iter().map(|&p| self.point(p)).collect())
    }
    fn path_points(&self, raw: &str) -> Vec<Value> {
        // Arcs/regions arrive as SVG paths; tessellate with the same parser
        // conversion uses. Separate subpaths stay separate polylines.
        match path_polylines(raw) {
            Some(paths) => paths.iter().filter(|p| p.len() >= 2).map(|p| self.points(p)).collect(),
            None => Vec::new(),
        }
    }
}

fn symbol_unit_json(sym: &EeSymbol) -> Value {
    let t = Transform { ox: snap_to_5px_grid(sym.bbox.x), oy: snap_to_5px_grid(sym.bbox.y) };
    let pins: Vec<Value> = sym.pins.iter().map(|pin| {
        // Body-side endpoint, same convention parse_pin validates (Y down
        // source): 0 = body left of the connection, 90 = below, etc.
        let length = if pin.pin_length.is_finite() { pin.pin_length } else { 0.0 };
        let (end_x, end_y) = match pin.rotation_deg.rem_euclid(360) {
            0 => (pin.pos_x - length, pin.pos_y),
            90 => (pin.pos_x, pin.pos_y + length),
            180 => (pin.pos_x + length, pin.pos_y),
            270 => (pin.pos_x, pin.pos_y - length),
            _ => (pin.pos_x, pin.pos_y),
        };
        json!({
            "Number": pin.designator, "Name": pin.name,
            "X": t.x(pin.pos_x), "Y": t.y(pin.pos_y),
            "EndX": t.x(end_x), "EndY": t.y(end_y),
            "Rotation": pin.rotation_deg, "Length": t.len(length),
            "Visible": pin.is_displayed, "NameVisible": pin.name_visible,
            "NumberVisible": pin.number_visible,
            "Inverted": pin.is_inverted, "Clock": pin.is_clock,
        })
    }).collect();
    let mut polylines: Vec<Value> = sym.polylines.iter().map(|line| json!({
        "Points": t.points(&line.points), "StrokeWidth": symbol_stroke_mm(line.stroke_width),
        "Fill": line.fill,
    })).collect();
    let mut arcs: Vec<Value> = Vec::new();
    for arc in &sym.arcs {
        for points in t.path_points(&arc.raw_path) {
            arcs.push(json!({"Points": points, "StrokeWidth": symbol_stroke_mm(arc.stroke_width)}));
        }
    }
    // Closed filled polylines already carry Fill; keep order stable.
    polylines.retain(|line| line["Points"].as_array().is_some_and(|p| p.len() >= 2));
    json!({
        // local.56: prefix distinguishes chip body (custom
        // border/fill) from passive graphics (AD blue) in preview.
        "Prefix": sym.info.prefix,
        "Pins": pins,
        "Rectangles": sym.rectangles.iter().map(|r| json!({
            // X/Y is the min corner in Y-up space.
            "X": t.x(r.pos_x), "Y": t.y(r.pos_y + r.height),
            "Width": t.len(r.width), "Height": t.len(r.height),
            "StrokeWidth": symbol_stroke_mm(r.stroke_width), "Fill": r.fill,
        })).collect::<Vec<_>>(),
        "Circles": sym.circles.iter().map(|c| json!({
            "X": t.x(c.center_x), "Y": t.y(c.center_y), "Radius": t.len(c.radius),
            "StrokeWidth": symbol_stroke_mm(c.stroke_width), "Fill": c.fill,
        })).collect::<Vec<_>>(),
        "Ellipses": sym.ellipses.iter().map(|e| json!({
            "X": t.x(e.center_x), "Y": t.y(e.center_y),
            "RadiusX": t.len(e.radius_x), "RadiusY": t.len(e.radius_y),
            "StrokeWidth": symbol_stroke_mm(e.stroke_width), "Fill": e.fill,
        })).collect::<Vec<_>>(),
        "Polylines": polylines,
        "Arcs": arcs,
        "Texts": sym.texts.iter().map(|text| json!({
            "X": t.x(text.pos_x), "Y": t.y(text.pos_y),
            // Source rotation is clockwise in Y-down space; negate for Y up.
            "Rotation": r4(-text.rotation_deg), "Text": text.text,
            "FontSize": r4(text.font_size_mm), "Anchor": text.anchor,
            "Hidden": text.is_hidden,
        })).collect::<Vec<_>>(),
    })
}

fn pad_points(pad: &EeFootprintPad, t: &Transform) -> Value {
    let raw = pad.points.trim();
    if raw.is_empty() { return json!([]); }
    if raw.starts_with(['M', 'm']) {
        let paths = t.path_points(raw);
        return paths.into_iter().next().unwrap_or_else(|| json!([]));
    }
    let values: Vec<f64> = raw.split(|c: char| c.is_whitespace() || c == ',')
        .filter(|s| !s.is_empty()).filter_map(|s| s.parse().ok()).collect();
    if values.len() < 6 || values.len() % 2 != 0 { return json!([]); }
    t.points(&values.chunks_exact(2).map(|pair| (pair[0], pair[1])).collect::<Vec<_>>())
}

fn slot_angle(pad: &EeFootprintPad) -> f64 {
    let values: Vec<f64> = pad.hole_points.split_whitespace()
        .filter_map(|s| s.parse().ok()).collect();
    if values.len() != 4 { return r4(-pad.rotation_deg); }
    // Reflect the Y-down center line into Y-up degrees.
    r4((-(values[3] - values[1])).atan2(values[2] - values[0]).to_degrees())
}

fn footprint_json(fp: &EeFootprint) -> Value {
    let t = Transform { ox: fp.bbox_x, oy: fp.bbox_y };
    let mut tracks: Vec<Value> = Vec::new();
    for track in &fp.tracks {
        let values: Vec<f64> = track.points.split_whitespace()
            .filter_map(|s| s.parse().ok()).collect();
        if values.len() < 4 || values.len() % 2 != 0 { continue; }
        let pts: Vec<(f64, f64)> = values.chunks_exact(2).map(|p| (p[0], p[1])).collect();
        tracks.push(json!({
            "Layer": track.layer_id, "Width": t.len(track.stroke_width.max(0.01)),
            "Points": t.points(&pts),
        }));
    }
    let mut arcs: Vec<Value> = Vec::new();
    for arc in &fp.arcs {
        for points in t.path_points(&arc.raw_path) {
            arcs.push(json!({
                "Layer": arc.layer_id, "Width": t.len(arc.stroke_width.max(0.01)),
                "Points": points,
            }));
        }
    }
    let mut regions: Vec<Value> = Vec::new();
    for region in &fp.solid_regions {
        for points in t.path_points(&region.raw_path) {
            regions.push(json!({"Layer": region.layer_id, "Points": points}));
        }
    }
    json!({
        "Name": fp.info.name,
        "Pads": fp.pads.iter().map(|pad| json!({
            "Number": pad.number, "X": t.x(pad.center_x), "Y": t.y(pad.center_y),
            "Width": t.len(pad.width), "Height": t.len(pad.height),
            "Shape": pad.shape.to_uppercase(), "Layer": pad.layer_id,
            // Source rotation is clockwise in Y-down space; negate for Y up.
            "Rotation": r4(-pad.rotation_deg),
            "HoleDiameter": t.len(pad.hole_radius * 2.0),
            "HoleLength": t.len(pad.hole_length), "SlotAngle": slot_angle(pad),
            "Plated": pad.is_plated, "Points": pad_points(pad, &t),
        })).collect::<Vec<_>>(),
        "Tracks": tracks,
        "Circles": fp.circles.iter().map(|c| json!({
            "X": t.x(c.cx), "Y": t.y(c.cy), "Radius": t.len(c.radius),
            "Width": t.len(c.stroke_width.max(0.01)), "Layer": c.layer_id,
        })).collect::<Vec<_>>(),
        "Arcs": arcs,
        "Rectangles": fp.rectangles.iter().map(|r| json!({
            "X": t.x(r.x), "Y": t.y(r.y + r.height),
            "Width": t.len(r.width), "Height": t.len(r.height),
            "Layer": r.layer_id, "StrokeWidth": t.len(r.stroke_width.max(0.01)),
        })).collect::<Vec<_>>(),
        "Texts": fp.texts.iter().map(|text| json!({
            "X": t.x(text.center_x), "Y": t.y(text.center_y),
            "Rotation": r4(-text.rotation_deg), "Text": text.text,
            // convert_footprint treats font_size as EE pixels.
            "FontSize": t.len(text.font_size.max(1.0)), "Layer": text.layer_id,
            "Visible": text.is_displayed, "Kind": text.kind,
        })).collect::<Vec<_>>(),
        "Holes": fp.holes.iter().map(|hole| json!({
            "X": t.x(hole.center_x), "Y": t.y(hole.center_y),
            "Diameter": t.len(hole.radius * 2.0),
        })).collect::<Vec<_>>(),
        "Regions": regions,
    })
}

/// Parse Wavefront OBJ text (EasyEDA channel: mm, embedded `newmtl`/`Kd`
/// materials when present) into a triangle mesh capped at MAX_PREVIEW_FACES.
pub fn parse_obj_mesh(obj: &str) -> Option<Value> {
    let mut vertices: Vec<[f64; 3]> = Vec::new();
    let mut materials: Vec<[f64; 3]> = Vec::new();
    let mut material_names: Vec<String> = Vec::new();
    let mut current_material: i64 = -1;
    let mut faces: Vec<[i64; 4]> = Vec::new();
    for line in obj.lines() {
        let mut parts = line.split_whitespace();
        match parts.next() {
            Some("v") => {
                let coords: Vec<f64> = parts.take(3).filter_map(|s| s.parse().ok()).collect();
                if coords.len() == 3 && coords.iter().all(|v| v.is_finite()) {
                    vertices.push([coords[0], coords[1], coords[2]]);
                } else {
                    vertices.push([0.0; 3]); // keep indices aligned
                }
            }
            Some("newmtl") => {
                material_names.push(parts.next().unwrap_or("").to_string());
                materials.push([0.75, 0.75, 0.75]);
            }
            Some("Kd") => {
                let rgb: Vec<f64> = parts.take(3).filter_map(|s| s.parse().ok()).collect();
                if rgb.len() == 3 {
                    if let Some(last) = materials.last_mut() {
                        *last = [rgb[0].clamp(0.0, 1.0), rgb[1].clamp(0.0, 1.0), rgb[2].clamp(0.0, 1.0)];
                    }
                }
            }
            Some("usemtl") => {
                let name = parts.next().unwrap_or("");
                current_material = material_names.iter().position(|n| n == name)
                    .map(|index| index as i64).unwrap_or(-1);
            }
            Some("f") => {
                let mut indices: Vec<i64> = Vec::new();
                for token in parts {
                    let head = token.split('/').next().unwrap_or("");
                    if let Ok(raw) = head.parse::<i64>() {
                        // OBJ indices are 1-based; negative counts from the end.
                        let index = if raw > 0 { raw - 1 } else { vertices.len() as i64 + raw };
                        if index >= 0 && (index as usize) < vertices.len() {
                            indices.push(index);
                        }
                    }
                }
                // Fan-triangulate polygons.
                for pair in indices.windows(2).skip(1) {
                    faces.push([indices[0], pair[0], pair[1], current_material]);
                }
            }
            _ => {}
        }
    }
    if vertices.is_empty() || faces.is_empty() { return None; }
    let source_faces = faces.len();
    let truncated = source_faces > MAX_PREVIEW_FACES;
    if truncated {
        let (clustered_vertices, clustered_faces) =
            cluster_decimate(&vertices, &faces, MAX_PREVIEW_FACES);
        vertices = clustered_vertices;
        faces = clustered_faces;
    }
    // Compact to referenced vertices only, centered on the bounding box.
    // The panel rotates about that centre and then offsets by the
    // rotated bounds (see placement_json), so the raw OBJ origin
    // (usually the XY centre, Z at the authored bottom) need not be
    // preserved here.
    let mut remap = vec![-1i64; vertices.len()];
    let mut used: Vec<[f64; 3]> = Vec::new();
    for face in &mut faces {
        for slot in &mut face[..3] {
            if remap[*slot as usize] < 0 {
                remap[*slot as usize] = used.len() as i64;
                used.push(vertices[*slot as usize]);
            }
            *slot = remap[*slot as usize];
        }
    }
    let mut min = [f64::INFINITY; 3];
    let mut max = [f64::NEG_INFINITY; 3];
    for vertex in &used {
        for axis in 0..3 {
            min[axis] = min[axis].min(vertex[axis]);
            max[axis] = max[axis].max(vertex[axis]);
        }
    }
    let center = [(min[0] + max[0]) / 2.0, (min[1] + max[1]) / 2.0, (min[2] + max[2]) / 2.0];
    Some(json!({
        "Vertices": used.iter().map(|v| json!([
            r4(v[0] - center[0]), r4(v[1] - center[1]), r4(v[2] - center[2]),
        ])).collect::<Vec<_>>(),
        "Faces": faces.iter().map(|f| json!([f[0], f[1], f[2], f[3]])).collect::<Vec<_>>(),
        "Materials": materials.iter().map(|m| json!([r4(m[0]), r4(m[1]), r4(m[2])])).collect::<Vec<_>>(),
        "Size": [r4(max[0] - min[0]), r4(max[1] - min[1]), r4(max[2] - min[2])],
        "SourceFaceCount": source_faces,
        "Truncated": truncated,
    }))
}

/// Placement of the 3D model on the footprint, in preview coordinates
/// (mm, Y up, footprint origin): `Translation` is where the rotated
/// model's bounding-box centre (XY) and lowest point (Z) land,
/// `Rotation` is the source `c_rotation` in degrees about X/Y/Z.
/// This is the same end state conversion writes to Altium
/// (`align_xy_to_projection` centres the rotated STEP bounds on the
/// source outline, `align_z_to_surface` puts the rotated minimum Z at
/// the authored `z`) and the same contract LCSC Workbench's OBJ
/// `normalize` path uses. The outline
/// projection centre is preferred over `c_origin` because it is
/// already in footprint coordinates and is what AD alignment targets;
/// `c_origin` (`translation_x/y_mm`) is the fallback when the source
/// carries no usable outline. `Projection` (the outline bounds) is
/// included when available so the panel can size the board from
/// footprint geometry instead of the placed mesh.
fn placement_json(model: &Ee3dModel) -> Value {
    let projection = model.projection_xy_mm.filter(|[[min_x, min_y], [max_x, max_y]]| {
        [min_x, min_y, max_x, max_y].iter().all(|v| v.is_finite())
            && max_x > min_x
            && max_y > min_y
    });
    let (center_x, center_y) = match projection {
        Some([[min_x, min_y], [max_x, max_y]]) => {
            ((min_x + max_x) / 2.0, (min_y + max_y) / 2.0)
        }
        None => (model.translation_x_mm, model.translation_y_mm),
    };
    let mut placement = json!({
        "Translation": [
            r4(center_x),
            r4(center_y),
            r4(model.translation_z_mm),
        ],
        "Rotation": [
            r4(model.rotation_x_deg),
            r4(model.rotation_y_deg),
            r4(model.rotation_z_deg),
        ],
    });
    if let Some([[min_x, min_y], [max_x, max_y]]) = projection {
        placement["Projection"] = json!([
            [r4(min_x), r4(min_y)],
            [r4(max_x), r4(max_y)],
        ]);
    }
    placement
}

/// Official drawing size cap, same as LCSC Workbench `drawing_image`
/// (MAX_DRAWING_BYTES). Larger drawings are dropped, never truncated.
pub const MAX_OFFICIAL_SVG_BYTES: usize = 768_000;

fn svg_attr<'a>(tag: &'a str, name: &str) -> Option<&'a str> {
    let bytes = tag.as_bytes();
    let mut from = 0;
    while let Some(pos) = tag[from..].find(name) {
        let start = from + pos;
        let before_ok = start == 0 || matches!(bytes[start - 1], b' ' | b'\t' | b'\n' | b'\r');
        let rest = &tag[start + name.len()..];
        let rest = rest.trim_start();
        if before_ok {
            if let Some(rest) = rest.strip_prefix('=') {
                let rest = rest.trim_start();
                if let Some(quote) = rest.chars().next().filter(|c| *c == '"' || *c == '\'') {
                    let value = &rest[quote.len_utf8()..];
                    if let Some(end) = value.find(quote) {
                        return Some(&value[..end]);
                    }
                }
            }
        }
        from = start + name.len();
    }
    None
}

fn svg_numbers(text: &str) -> Vec<f64> {
    let mut out = Vec::new();
    let bytes = text.as_bytes();
    let mut i = 0;
    while i < bytes.len() {
        let start = i;
        if bytes[i] == b'-' || bytes[i] == b'+' { i += 1; }
        let mut digits = false;
        while i < bytes.len() && (bytes[i].is_ascii_digit() || bytes[i] == b'.') {
            if bytes[i].is_ascii_digit() { digits = true; }
            i += 1;
        }
        if digits {
            if i < bytes.len() && (bytes[i] == b'e' || bytes[i] == b'E') {
                let mut j = i + 1;
                if j < bytes.len() && (bytes[j] == b'-' || bytes[j] == b'+') { j += 1; }
                if j < bytes.len() && bytes[j].is_ascii_digit() {
                    while j < bytes.len() && bytes[j].is_ascii_digit() { j += 1; }
                    i = j;
                }
            }
            if let Ok(value) = text[start..i].parse::<f64>() {
                if value.is_finite() { out.push(value); }
            }
        } else {
            i = start + 1;
        }
    }
    out
}

/// Validate one official drawing before it reaches the WebView2 page,
/// following Workbench `drawing_image`: size cap, no doctype/comment
/// (`<!`), root `<svg>` with a finite positive viewBox, at least one
/// shape. Stricter than Workbench where the page inlines the markup:
/// script/foreignObject elements, `on*` event attributes, non-fragment
/// hrefs and CSS `@import`/`url(` are rejected outright (the caller
/// falls back to geometry rendering, so rejection never blanks).
pub fn sanitize_official_svg(markup: &str) -> Option<[f64; 4]> {
    if markup.is_empty() || markup.len() > MAX_OFFICIAL_SVG_BYTES { return None; }
    let lower = markup.to_ascii_lowercase();
    if lower.contains("<!") || lower.contains("<script") || lower.contains("<foreignobject") {
        return None;
    }
    if lower.contains("@import") || lower.contains("url(") || lower.contains("javascript:") {
        return None;
    }
    // Event-handler attributes and external references, scanned per tag.
    let mut rest = markup;
    while let Some(open) = rest.find('<') {
        let Some(close) = rest[open..].find('>') else { return None };
        let tag = &rest[open..open + close + 1];
        let tag_lower = tag.to_ascii_lowercase();
        for (index, _) in tag_lower.match_indices(" on") {
            let after = &tag_lower[index + 3..];
            let name_len = after.bytes().take_while(|b| b.is_ascii_alphabetic()).count();
            if name_len > 0 && after[name_len..].trim_start().starts_with('=') {
                return None;
            }
        }
        for href in ["href", "xlink:href"] {
            if let Some(value) = svg_attr(tag, href) {
                if !value.trim_start().starts_with('#') { return None; }
            }
        }
        rest = &rest[open + close + 1..];
    }
    let root_start = lower.find("<svg")?;
    let root_end = markup[root_start..].find('>')? + root_start;
    let view_box = svg_numbers(svg_attr(&markup[root_start..=root_end], "viewBox")?);
    if view_box.len() != 4 { return None; }
    let bounds = [view_box[0], view_box[1], view_box[2], view_box[3]];
    if !(bounds[2] > 0.0 && bounds[2] <= 500_000.0 && bounds[3] > 0.0 && bounds[3] <= 500_000.0) {
        return None;
    }
    let has_shape = ["<path", "<rect", "<circle", "<ellipse", "<line", "<polyline", "<polygon"]
        .iter().any(|tag| lower.contains(tag));
    if !has_shape { return None; }
    Some(bounds)
}

/// Pin endpoints from an official symbol SVG, in SVG units (Y down),
/// mirroring Workbench `extract_symbol_pins`: `part_pin` groups carry
/// `c_spicepin`/`c_origin`, the stem `<path>` gives the body-side end.
fn official_symbol_pins(markup: &str) -> Vec<Value> {
    let mut pins = Vec::new();
    let mut rest = markup;
    while let Some(pos) = rest.find("c_partid=\"part_pin\"") {
        let group_start = rest[..pos].rfind('<').unwrap_or(pos);
        let Some(group_end) = rest[pos..].find("</g>") else { break };
        let group = &rest[group_start..pos + group_end + 4];
        rest = &rest[pos + group_end + 4..];
        let open_end = group.find('>').unwrap_or(group.len());
        let open_tag = &group[..open_end];
        let origin = svg_numbers(svg_attr(open_tag, "c_origin").unwrap_or_default());
        if origin.len() < 2 { continue; }
        let (mut x1, mut y1) = (origin[0], origin[1]);
        let (mut x2, mut y2) = (x1, y1);
        let mut found_stem = false;
        let mut scan = group;
        while let Some(path_pos) = scan.find("<path") {
            let Some(path_end) = scan[path_pos..].find('>') else { break };
            let path_tag = &scan[path_pos..path_pos + path_end + 1];
            scan = &scan[path_pos + path_end + 1..];
            if svg_attr(path_tag, "display") == Some("none") { continue; }
            let Some(d) = svg_attr(path_tag, "d") else { continue };
            let nums = svg_numbers(d);
            let command = d.chars().find(|c| c.is_ascii_alphabetic());
            match (command, nums.len()) {
                (Some('M'), n) if n >= 3 && d.contains('h') => {
                    x1 = nums[0]; y1 = nums[1]; x2 = x1 + nums[2]; y2 = y1; found_stem = true;
                }
                (Some('M'), n) if n >= 3 && d.contains('v') => {
                    x1 = nums[0]; y1 = nums[1]; x2 = x1; y2 = y1 + nums[2]; found_stem = true;
                }
                (Some('M'), n) if n >= 4 => {
                    x1 = nums[0]; y1 = nums[1];
                    if d.contains('l') && !d.contains('L') {
                        x2 = x1 + nums[2]; y2 = y1 + nums[3];
                    } else {
                        x2 = nums[2]; y2 = nums[3];
                    }
                    found_stem = true;
                }
                _ => {}
            }
            if found_stem { break; }
        }
        if !found_stem {
            let rotation = svg_attr(open_tag, "c_rotation")
                .and_then(|v| v.parse::<f64>().ok()).unwrap_or(0.0);
            let rad = (rotation + 180.0).to_radians();
            x2 = x1 + rad.cos() * 18.0;
            y2 = y1 - rad.sin() * 18.0;
        }
        let mut texts: Vec<String> = Vec::new();
        let mut scan = group;
        while let Some(text_pos) = scan.find("<text") {
            let Some(open_end) = scan[text_pos..].find('>') else { break };
            let Some(close) = scan[text_pos..].find("</text>") else { break };
            let value = scan[text_pos + open_end + 1..text_pos + close].trim().to_string();
            if !value.is_empty() { texts.push(value); }
            scan = &scan[text_pos + close + 7..];
        }
        let mut number = svg_attr(open_tag, "c_spicepin").unwrap_or_default().trim().to_string();
        if number.is_empty() {
            if let Some(last) = texts.last() { number = last.clone(); }
        }
        let name = texts.iter().find(|t| *t != &number).cloned().unwrap_or_default();
        pins.push(json!({
            "Number": number, "Name": name,
            "X": r4(x1), "Y": r4(y1), "EndX": r4(x2), "EndY": r4(y2),
        }));
    }
    pins
}

/// Pad centres/sizes from an official footprint SVG, in SVG units,
/// mirroring Workbench `extract_footprint_from_svg` pad handling.
fn official_footprint_pads(markup: &str) -> Vec<Value> {
    let mut pads = Vec::new();
    let mut rest = markup;
    while let Some(pos) = rest.find("c_partid=\"part_pad\"") {
        let group_start = rest[..pos].rfind('<').unwrap_or(pos);
        let Some(group_end) = rest[pos..].find("</g>") else { break };
        let group = &rest[group_start..pos + group_end + 4];
        rest = &rest[pos + group_end + 4..];
        let open_end = group.find('>').unwrap_or(group.len());
        let open_tag = &group[..open_end];
        let origin = svg_numbers(svg_attr(open_tag, "c_origin").unwrap_or_default());
        if origin.len() < 2 { continue; }
        let parse = |name: &str| svg_attr(open_tag, name)
            .and_then(|v| v.parse::<f64>().ok()).unwrap_or(0.0);
        pads.push(json!({
            "Number": svg_attr(open_tag, "number").unwrap_or_default().trim(),
            "X": r4(origin[0]), "Y": r4(origin[1]),
            "Width": r4(parse("c_width").abs()), "Height": r4(parse("c_height").abs()),
            "Rotation": r4(parse("c_rotation")),
            "Layer": svg_attr(open_tag, "layerid").unwrap_or_default(),
            "Shape": svg_attr(open_tag, "c_shape").unwrap_or_default(),
        }));
    }
    pads
}

/// Build the `Official` preview section from a `/svgs` payload:
/// docType 2/6 symbol drawings (one per unit) and the docType 4
/// footprint drawing, each sanitized, with pin/pad coordinates in SVG
/// units for the cross-probe overlay. None when nothing usable arrived.
pub fn official_drawings_json(payload: &Value) -> Option<Value> {
    let records = payload.get("result")?.as_array()?;
    let mut symbols: Vec<Value> = Vec::new();
    let mut footprint: Value = Value::Null;
    for record in records {
        let doc_type = record.get("docType").and_then(Value::as_i64);
        let Some(svg) = record.get("svg").and_then(Value::as_str) else { continue };
        let Some(view_box) = sanitize_official_svg(svg) else { continue };
        match doc_type {
            Some(2) | Some(6) => symbols.push(json!({
                "Svg": svg,
                "ViewBox": view_box.iter().map(|v| r4(*v)).collect::<Vec<_>>(),
                "Pins": official_symbol_pins(svg),
            })),
            Some(4) if footprint.is_null() => {
                footprint = json!({
                    "Svg": svg,
                    "ViewBox": view_box.iter().map(|v| r4(*v)).collect::<Vec<_>>(),
                    "Pads": official_footprint_pads(svg),
                });
            }
            _ => {}
        }
    }
    if symbols.is_empty() && footprint.is_null() { return None; }
    Some(json!({ "Symbols": symbols, "Footprint": footprint }))
}

pub fn build_preview_json(
    code: &str,
    symbol: &EeSymbol,
    footprint: &EeFootprint,
    obj: Option<&str>,
    official: Option<Value>,
) -> Value {
    let mut units = vec![symbol_unit_json(symbol)];
    units.extend(symbol.sub_symbols.iter().map(symbol_unit_json));
    let model = obj.and_then(parse_obj_mesh).map(|mut mesh| {
        if let Some(model) = &footprint.model_3d {
            mesh["Name"] = json!(model.name);
            mesh["Placement"] = placement_json(model);
        }
        mesh
    });
    json!({
        "Version": 1,
        "Code": code,
        "Unit": "mm",
        "YAxis": "up",
        "Symbol": { "Name": symbol.info.name, "Units": units },
        "Footprint": footprint_json(footprint),
        "Model3d": model,
        // Official pre-rendered drawings (lceda.cn /svgs) or null; the
        // panel renders these for the symbol and falls back to the
        // geometry above when absent.
        "Official": official,
    })
}

pub async fn run(code: &str, output: &std::path::Path, api: &EasyedaApi) -> Result<()> {
    if !code.starts_with('C') || code.len() < 2 || !code[1..].bytes().all(|b| b.is_ascii_digit()) {
        return Err(Error::InvalidArg("invalid preview component code".into()));
    }
    // CAD 与官方 SVG 并行获取（互不依赖）；3D OBJ 依赖 CAD 里的
    // model uuid，只能在 CAD 回来后取。SVG 失败仍是 best-effort。
    let (cad, official_payload) = tokio::join!(api.get_cad_data(code), api.get_preview_svgs(code));
    let cad = cad?;
    let returned = cad.get("lcsc").and_then(|v| v.get("number"))
        .and_then(Value::as_str).unwrap_or_default();
    if !returned.eq_ignore_ascii_case(code) {
        return Err(Error::Api(format!(
            "requested {code}, response identified as {returned:?}; refusing to preview a different component"
        )));
    }
    let symbol = crate::easyeda::parser::parse_symbol(&cad)?;
    let footprint = crate::easyeda::parser::parse_footprint(&cad)?;
    // 3D is best-effort: any failure leaves Model3d null for the panel.
    let obj = match &footprint.model_3d {
        Some(model) if !model.uuid.is_empty() => match api.get_obj(&model.uuid).await {
            Ok(text) => text,
            Err(error) => {
                eprintln!("  preview-3d: {error}");
                None
            }
        },
        _ => None,
    };
    // Official drawings are best-effort too: failure leaves Official
    // null and the panel renders geometry instead of blanking.
    let official = official_payload.and_then(|payload| official_drawings_json(&payload));
    let document = build_preview_json(code, &symbol, &footprint, obj.as_deref(), official);
    std::fs::write(output, serde_json::to_vec(&document)?)?;
    eprintln!(
        "  preview: {} pins, {} pads, 3d {}, official {}",
        symbol.pins.len(),
        footprint.pads.len(),
        if document["Model3d"].is_null() { "unavailable" } else { "available" },
        if document["Official"].is_null() { "unavailable" } else { "available" }
    );
    Ok(())
}

#[cfg(test)]
mod tests {
    use super::*;
    use crate::easyeda::parser::{parse_footprint, parse_symbol};

    fn fixture_cad() -> Value {
        // BBox center (400,300); pin 1 connects at (370,300) body toward +x
        // (rotation 180), pin 2 at (430,300) body toward -x (rotation 0).
        json!({
            "lcsc": {"number": "C000001"},
            "dataStr": {
                "head": {"x": 400, "y": 300, "c_para": {"name": "TESTCHIP", "pre": "U", "package": "SOT-23"}},
                "BBox": {"x": 380, "y": 280, "width": 40, "height": 40},
                "shape": [
                    "R~385~285~~~30~30~#800000~1~0~none~r1~0",
                    "C~400~300~5~#800000~1~0~none~c1~0",
                    "E~400~310~8~4~#800000~1~0~none~e1~0",
                    "PL~390 320 400 325 410 320~#800000~1~0~none~pl1~0",
                    "A~M 390 290 A 10 10 0 0 1 410 290~0~#800000~1~0~none~a1~0",
                    "T~L~400~330~0~#000000~Arial~7pt~normal~normal~middle~~HELLO~1~middle",
                    "P~show~0~1~385~300~180~p1~0^^370~300^^M 385 300 h -15~#800^^1~388~296~0~IN~start^^1~378~294~0~1~end^^0^^0",
                    "P~show~0~2~415~300~0~p2~0^^430~300^^M 415 300 h 15~#800^^1~404~296~0~OUT~end^^1~418~294~0~2~start^^0^^0"
                ]
            },
            "packageDetail": {
                "title": "SOT-23",
                "dataStr": {
                    "head": {"x": 400, "y": 300, "c_para": {"package": "SOT-23"}},
                    "canvas": "0~0~0~0~0~0~0~0~0~0~0~0~0~0~0~0~400~300",
                    "shape": [
                        "PAD~RECT~390~290~6~4~1~~1~0~~0~~0~~Y",
                        "PAD~ELLIPSE~410~310~6~6~1~~2~1.5~~0~~0~~Y",
                        "PAD~POLYGON~400~300~8~8~1~~3~0~396 296 404 296 404 304 396 304~0~~0~~Y",
                        "TRACK~1~3~~385 285 415 285 415 315",
                        "CIRCLE~400~300~12~0.5~3",
                        "ARC~0.5~3~~M 388 300 A 12 12 0 0 1 412 300",
                        "RECT~385~285~30~30~3~~~0.5",
                        "TEXT~P~400~280~0.5~0~~3~~5~U?~1",
                        "HOLE~400~300~2",
                        "SOLIDREGION~3~~M 390 290 L 410 290 L 410 310 L 390 310 Z~solid"
                    ]
                }
            }
        })
    }

    #[test]
    fn preview_geometry_is_mm_y_up() {
        let cad = fixture_cad();
        let symbol = parse_symbol(&cad).unwrap();
        let footprint = parse_footprint(&cad).unwrap();
        let doc = build_preview_json("C000001", &symbol, &footprint, None, None);
        assert_eq!(doc["Unit"], "mm");
        assert_eq!(doc["YAxis"], "up");
        assert!(doc["Model3d"].is_null());
        let unit = &doc["Symbol"]["Units"][0];
        // Pin 1 connection 30px left of center -> -7.62mm; body end -3.81mm.
        assert_eq!(unit["Pins"][0]["Number"], "1");
        assert_eq!(unit["Pins"][0]["Name"], "IN");
        assert_eq!(unit["Pins"][0]["X"], -7.62);
        assert_eq!(unit["Pins"][0]["EndX"], -3.81);
        assert_eq!(unit["Pins"][1]["X"], 7.62);
        assert_eq!(unit["Pins"][1]["EndX"], 3.81);
        // Rectangle min corner: x=(385-400)*0.254, y=-(285+30-300)*0.254.
        assert_eq!(unit["Rectangles"][0]["X"], -3.81);
        assert_eq!(unit["Rectangles"][0]["Y"], -3.81);
        assert_eq!(unit["Rectangles"][0]["Width"], 7.62);
        assert_eq!(unit["Circles"][0]["Radius"], 1.27);
        assert_eq!(unit["Ellipses"][0]["Y"], -2.54);
        assert_eq!(unit["Polylines"][0]["Points"][1], json!([0.0, -6.35]));
        assert!(unit["Arcs"][0]["Points"].as_array().unwrap().len() > 2);
        assert_eq!(unit["Texts"][0]["Text"], "HELLO");
        let fp = &doc["Footprint"];
        // Pad 1 center (-10px,+10px up) -> (-2.54, 2.54); hole pad 2.
        assert_eq!(fp["Pads"][0]["X"], -2.54);
        assert_eq!(fp["Pads"][0]["Y"], 2.54);
        assert_eq!(fp["Pads"][0]["Width"], 1.524);
        assert_eq!(fp["Pads"][1]["HoleDiameter"], 0.762);
        assert_eq!(fp["Pads"][2]["Points"].as_array().unwrap().len(), 4);
        assert_eq!(fp["Tracks"][0]["Points"][0], json!([-3.81, 3.81]));
        assert_eq!(fp["Texts"][0]["Text"], "U?");
        assert_eq!(fp["Holes"][0]["Diameter"], 1.016);
        assert_eq!(fp["Regions"][0]["Points"].as_array().unwrap().len(), 5);
    }

    #[test]
    fn obj_mesh_parses_materials_and_centers() {
        let obj = "newmtl body\nKd 0.2 0.2 0.2\nv 0 0 0\nv 2 0 0\nv 2 1 0\nv 0 1 1\nusemtl body\nf 1/1/1 2/1/1 3/1/1 4/1/1\n";
        let mesh = parse_obj_mesh(obj).unwrap();
        assert_eq!(mesh["Faces"].as_array().unwrap().len(), 2);
        assert_eq!(mesh["Faces"][0], json!([0, 1, 2, 0]));
        assert_eq!(mesh["Materials"][0], json!([0.2, 0.2, 0.2]));
        assert_eq!(mesh["Size"], json!([2.0, 1.0, 1.0]));
        // Centered: first vertex (0,0,0) -> (-1,-0.5,-0.5).
        assert_eq!(mesh["Vertices"][0], json!([-1.0, -0.5, -0.5]));
        assert_eq!(mesh["Truncated"], false);
        assert!(parse_obj_mesh("v 0 0 0\n").is_none());
        assert!(parse_obj_mesh("").is_none());
    }

    fn fixture_with_model(svgnode: Value) -> Value {
        let mut cad = fixture_cad();
        cad["packageDetail"]["dataStr"]["shape"]
            .as_array_mut()
            .unwrap()
            .push(json!(format!("SVGNODE~{svgnode}")));
        cad
    }

    #[test]
    fn placement_prefers_projection_center_and_carries_rotation() {
        // C48997937 shape: c_rotation 0,0,90 and z -13.7795px = -3.5mm
        // (through-hole pins below the board). c_origin is offset from
        // the outline centre; the projection centre must win, matching
        // align_xy_to_projection on the Altium side.
        let cad = fixture_with_model(json!({
            "attrs": {
                "uuid": "a5868fa2538948c18b4c4c1e84b6a92a",
                "title": "RES-ADJ-TH_3296W",
                "c_etype": "outline3D",
                "c_origin": "404,296",
                "c_rotation": "0,0,90",
                "z": "-13.7795",
            },
            "childNodes": [{
                "nodeName": "polyline",
                "attrs": {"points": "392 284 412 284 412 316 392 316 392 284"},
            }],
        }));
        let symbol = parse_symbol(&cad).unwrap();
        let footprint = parse_footprint(&cad).unwrap();
        let obj = "v 0 0 0\nv 2 0 0\nv 0 1 1\nf 1 2 3\n";
        let doc = build_preview_json("C48997937", &symbol, &footprint, Some(obj), None);
        let placement = &doc["Model3d"]["Placement"];
        // Outline px x 392..412, y 284..316 about origin (400,300):
        // mm x -2.032..3.048 (centre 0.508), y -4.064..4.064.
        assert_eq!(placement["Projection"], json!([[-2.032, -4.064], [3.048, 4.064]]));
        assert_eq!(placement["Translation"], json!([0.508, 0.0, -3.5]));
        assert_eq!(placement["Rotation"], json!([0.0, 0.0, 90.0]));
        assert_eq!(doc["Model3d"]["Name"], "RES-ADJ-TH_3296W");
    }

    #[test]
    fn placement_falls_back_to_c_origin_without_projection() {
        let cad = fixture_with_model(json!({
            "attrs": {
                "uuid": "9adfdf34b7774b23880141fd3e8b4dbb",
                "title": "SOIC-16",
                "c_etype": "outline3D",
                "c_origin": "402,298",
                "c_rotation": "0,0,0",
                "z": "0",
            },
        }));
        let symbol = parse_symbol(&cad).unwrap();
        let footprint = parse_footprint(&cad).unwrap();
        let obj = "v 0 0 0\nv 2 0 0\nv 0 1 1\nf 1 2 3\n";
        let doc = build_preview_json("C7512", &symbol, &footprint, Some(obj), None);
        let placement = &doc["Model3d"]["Placement"];
        // c_origin (402,298) about canvas origin (400,300), Y up.
        assert_eq!(placement["Translation"], json!([0.508, 0.508, 0.0]));
        assert_eq!(placement["Rotation"], json!([0.0, 0.0, 0.0]));
        assert!(placement.get("Projection").is_none());
    }

    // Trimmed from the real C7420318 lceda.cn /svgs payload (2026-12-14):
    // symbol viewBox 358.9 323 62.1 34, pins A/1 and K/2, #880000 stems.
    const OFFICIAL_SYMBOL: &str = r##"<svg xmlns="http://www.w3.org/2000/svg" width="62.1" height="34" viewBox="358.9 323 62.1 34"><style type="text/css">path {stroke-linejoin:round;}</style><rect x="358.9" y="323" width="62.1" height="34" fill="#FFFFFF" stroke="none"/><g c_origin="390,340" c_para="pre`D?`name`1N4148W_C7420318`" ><g c_partid="part_pin" c_spicepin="1" c_origin="370,340" c_rotation="180"><circle c_pindot="true" cx="370" cy="340" r="2" fill="#4F4F4F" stroke="none" /><path d="M 370 340 h 10" fill="none" stroke="#880000" stroke-width="1"/><text x="383" y="343" fill="#0000FF" display="none">A</text><text x="377" y="339" fill="#0000FF" display="none">1</text></g><g c_partid="part_pin" c_spicepin="2" c_origin="410,340" c_rotation="0"><circle c_pindot="true" cx="410" cy="340" r="2" fill="#4F4F4F" stroke="none" /><path d="M 410 340 h -10" fill="none" stroke="#880000" stroke-width="1"/><text x="397" y="343" fill="#0000FF" display="none">K</text><text x="403" y="339" fill="#0000FF" display="none">2</text></g><path d="M 385 347 L 395 340 L 385 333 Z" stroke="#880000" stroke-width="1" fill="none" /></g></svg>"##;
    const OFFICIAL_FOOTPRINT: &str = r##"<svg xmlns="http://www.w3.org/2000/svg" viewBox="3981.6 2986.6 36.1 27.9"><style>*[layerid="1"] {stroke:#FF0000;fill:#FF0000;} *[layerid="7"] {stroke:#800080;fill:#800080;fill-opacity:0.7;}</style><rect x="3981.6" y="2986.6" width="36.1" height="27.9" fill="#000000"/><g c_partid="part_pad" c_origin="3993.66,3000.5" layerid="1" number="1" c_rotation="180" c_width="3.4646" c_height="3.7795" c_shape="RECT"><path d="M3993 2998L3993 3002" layerid="7" stroke-width="4.2"/></g><g c_partid="part_pad" c_origin="4006.34,3000.5" layerid="1" number="2" c_rotation="180" c_width="3.4646" c_height="3.7795" c_shape="RECT"><path d="M4006 2998L4006 3002" layerid="7" stroke-width="4.2"/></g></svg>"##;

    #[test]
    fn official_drawings_sanitize_and_extract() {
        let payload = json!({"result": [
            {"docType": 2, "svg": OFFICIAL_SYMBOL},
            {"docType": 4, "svg": OFFICIAL_FOOTPRINT},
            {"docType": 4, "svg": OFFICIAL_FOOTPRINT},
        ]});
        let official = official_drawings_json(&payload).unwrap();
        let symbol = &official["Symbols"][0];
        assert_eq!(symbol["ViewBox"], json!([358.9, 323.0, 62.1, 34.0]));
        assert!(symbol["Svg"].as_str().unwrap().contains("#880000"));
        assert_eq!(symbol["Pins"][0]["Number"], "1");
        assert_eq!(symbol["Pins"][0]["Name"], "A");
        assert_eq!(symbol["Pins"][0]["X"], 370.0);
        assert_eq!(symbol["Pins"][0]["EndX"], 380.0);
        assert_eq!(symbol["Pins"][1]["Name"], "K");
        assert_eq!(symbol["Pins"][1]["EndX"], 400.0);
        let footprint = &official["Footprint"];
        assert!(footprint["Svg"].as_str().unwrap().contains("#FF0000"));
        assert_eq!(footprint["Pads"][0]["Number"], "1");
        assert_eq!(footprint["Pads"][1]["X"], 4006.34);
        assert_eq!(footprint["Pads"][0]["Width"], 3.4646);
    }

    #[test]
    fn official_svg_rejects_active_content() {
        let base = OFFICIAL_SYMBOL;
        assert!(sanitize_official_svg(base).is_some());
        for bad in [
            base.replace("</svg>", "<script>alert(1)</script></svg>"),
            base.replace("</svg>", "<foreignObject></foreignObject></svg>"),
            base.replace("<rect", "<rect onload=\"alert(1)\""),
            base.replace("<rect", "<rect onclick='alert(1)'"),
            format!("<!DOCTYPE svg>{base}"),
            base.replace("fill=\"#FFFFFF\"", "fill=\"url(http://evil.example/x)\""),
            base.replace("<path", "<a href=\"https://evil.example\"><path"),
            base.replace("viewBox=\"358.9 323 62.1 34\"", "viewBox=\"0 0 0 0\""),
            "not svg".to_string(),
            format!("<svg viewBox=\"0 0 10 10\">{}</svg>", "<rect/>".repeat(MAX_OFFICIAL_SVG_BYTES / 7)),
        ] {
            assert!(sanitize_official_svg(&bad).is_none(), "must reject: {:.80}", bad);
        }
        // A rejected drawing drops out; the rest still renders.
        let payload = json!({"result": [
            {"docType": 2, "svg": base.replace("</svg>", "<script>x</script></svg>")},
            {"docType": 4, "svg": OFFICIAL_FOOTPRINT},
        ]});
        let official = official_drawings_json(&payload).unwrap();
        assert_eq!(official["Symbols"].as_array().unwrap().len(), 0);
        assert!(!official["Footprint"].is_null());
        assert!(official_drawings_json(&json!({"result": []})).is_none());
    }

    #[test]
    fn obj_mesh_decimates_above_cap() {
        let mut obj = String::from("v 0 0 0\nv 1 0 0\nv 0 1 0\n");
        for _ in 0..(MAX_PREVIEW_FACES + 5_000) {
            obj.push_str("f 1 2 3\n");
        }
        let mesh = parse_obj_mesh(&obj).unwrap();
        assert_eq!(mesh["SourceFaceCount"], MAX_PREVIEW_FACES + 5_000);
        assert_eq!(mesh["Truncated"], true);
        assert!(mesh["Faces"].as_array().unwrap().len() <= MAX_PREVIEW_FACES);
    }

    fn grid_obj(cells: usize) -> String {
        let mut obj = String::new();
        for y in 0..=cells {
            for x in 0..=cells {
                obj.push_str(&format!("v {} {} 0\n", x as f64 / cells as f64, y as f64 / cells as f64));
            }
        }
        let row = cells + 1;
        for y in 0..cells {
            for x in 0..cells {
                let a = y * row + x + 1;
                obj.push_str(&format!("f {} {} {}\n", a, a + 1, a + row));
                obj.push_str(&format!("f {} {} {}\n", a + 1, a + row + 1, a + row));
            }
        }
        obj
    }

    #[test]
    fn obj_mesh_31k_faces_stays_intact() {
        // C660942-class detailed SOIC: 31,376 source faces must not be
        // sampled into a holey ghost body.
        let mesh = parse_obj_mesh(&grid_obj(126)).unwrap(); // 31,752 faces
        assert_eq!(mesh["Truncated"], false);
        assert_eq!(mesh["Faces"].as_array().unwrap().len(), 31_752);
    }

    #[test]
    fn obj_mesh_cluster_decimation_keeps_surface() {
        let mesh = parse_obj_mesh(&grid_obj(220)).unwrap(); // 96,800 faces
        assert_eq!(mesh["Truncated"], true);
        let faces = mesh["Faces"].as_array().unwrap();
        assert!(faces.len() <= MAX_PREVIEW_FACES, "faces={}", faces.len());
        // Clustering merges vertices instead of dropping every Nth face,
        // so coverage stays dense rather than checkerboard-holey.
        assert!(faces.len() > MAX_PREVIEW_FACES / 4, "faces={}", faces.len());
        for face in faces {
            let f = face.as_array().unwrap();
            assert!(f[0] != f[1] && f[1] != f[2] && f[0] != f[2], "degenerate {face}");
        }
    }
}

use altium::coord::{Coord, CoordPoint};
use altium::enums::{PinElectricalType, PinOrientation, TextJustification};
use altium::sch::primitives::PrimitiveCommon;
use altium::sch::{
    Arc, Component, Ellipse, Implementation, Label, Parameter, Pin, Polygon, Polyline, Rectangle,
};

use crate::easyeda::canvas::snap_to_5px_grid;
use crate::easyeda::geometry::{path_polylines, single_arc};
use crate::easyeda::types::{
    EeSymbol, EeSymbolArc, EeSymbolCircle, EeSymbolEllipse, EeSymbolPin,
    EeSymbolPolyline, EeSymbolRectangle, EeSymbolText,
};

pub(crate) const ALTIUM_BODY_FILL_BGR: i32 = 0x00B0_FFFF;
const ALTIUM_BODY_BORDER_BGR: i32 = 0x0000_0080;
/// local.56 (Sato): non-body graphics follow the AD blue
/// convention, not the source color (the source is not blue
/// either; AD generally draws them blue): resistor/capacitor
/// outline blue with no fill, arrow/diode blue border and blue
/// fill, chip body rectangle yellow fill with red/maroon border
/// (custom BorderColor/BodyFill in appearance). Only the chip
/// body rectangle (largest rectangle of a non-passive unit) is
/// body-governed; every other graphic is AD blue #0000FF.
pub(crate) const AD_GRAPHIC_BLUE_BGR: i32 = 0x00FF_0000;

/// local.55 graphic-vs-body fill detection, local.56 color:
/// a source shape explicitly filled with a saturated color or
/// near-black is a graphic; its fill becomes AD blue, not the
/// source color. Neutral fills (white/pale) stay body-governed
/// where the shape itself is a body shape.
fn graphic_fill(source: Option<i32>) -> Option<i32> {
    let bgr = source?;
    let (r, g, b) = (bgr & 255, (bgr >> 8) & 255, (bgr >> 16) & 255);
    let (hi, lo) = (r.max(g).max(b), r.min(g).min(b));
    (hi - lo > 0x40 || hi < 0x40).then_some(AD_GRAPHIC_BLUE_BGR)
}

pub fn convert_symbol(
    ee: &EeSymbol,
    custom_fields: &[(String, String)],
    use_custom_pin_font: bool,
) -> Component {
    let font_id_for_text: i32 = if use_custom_pin_font { 2 } else { 1 };
    let origin_x = snap_to_5px_grid(ee.bbox.x);
    let origin_y = snap_to_5px_grid(ee.bbox.y);

    let model = super::naming::model_name(&ee.info);
    let mut comp = Component::new(model.clone());

    // Parameter string when the source carries the attributes, else the
    // source/product description, else brand+model; never left empty.
    let description = super::naming::symbol_description(&ee.info);
    comp.description = if description.is_empty() {
        None
    } else {
        Some(description.clone())
    };

    let raw_prefix = ee.info.prefix.replace('?', "");
    comp.designator_prefix = if raw_prefix.is_empty() {
        None
    } else {
        Some(raw_prefix.clone())
    };
    comp.lib_reference = Some(model.clone());
    // Pure model; the LCSC code lives in the `LCSC Part` parameter.
    comp.design_item_id = Some(model);

    comp.area_color = ALTIUM_BODY_FILL_BGR;
    comp.color = ALTIUM_BODY_BORDER_BGR;
    comp.part_id_locked = true;

    let units: Vec<&EeSymbol> = std::iter::once(ee).chain(ee.sub_symbols.iter()).collect();
    comp.part_count = units.len() as i32;
    comp.current_part_id = 1;
    comp.display_mode_count = 1;

    for (i, unit) in units.iter().enumerate() {
        let owner_part_id = (i + 1) as i32;
        emit_unit(
            unit,
            owner_part_id,
            origin_x,
            origin_y,
            use_custom_pin_font,
            font_id_for_text,
            &mut comp,
        );
    }

    // local.57-59: pins keep original length and are written first;
    // every graphic record follows (diode/MOSFET graphics cover the
    // pin lines, no distinction by kind) and the unfilled border
    // layer still closes the stream last (IndexInSheet highest).
    comp.add_default_labels(&raw_prefix, font_id_for_text);
    // Passives compose value/rating/package when every segment is known;
    // chips use the model; anything uncomposable keeps the original Comment
    // (source value, else model/name as before).
    let composed = super::naming::passive_comment(&ee.info);
    let value = if let Some(comment) = composed.as_deref() { comment }
        else if !ee.info.value.trim().is_empty() { ee.info.value.trim() }
        else if matches!(raw_prefix.to_ascii_uppercase().as_str(), "R" | "C" | "L") { ee.info.name.as_str() }
        else if !ee.info.mpn.trim().is_empty() { ee.info.mpn.trim() }
        else { ee.info.name.as_str() };
    comp.comment = Some(value.to_owned());
    for parameter in &mut comp.parameters {
        if parameter.name.eq_ignore_ascii_case("Comment") { parameter.value = value.to_owned(); }
    }

    if let Some(desc) = &comp.description {
        if !desc.trim().is_empty() {
            comp.parameters.push(make_parameter("Description", desc, font_id_for_text));
        }
    }
    for (k, v) in builtin_parameters(ee).iter().chain(custom_fields.iter()) {
        comp.parameters.push(make_parameter(k, v, font_id_for_text));
    }

    if !ee.info.package.is_empty() {
        comp.implementations.push(make_implementation(&ee.info.package));
    }

    comp
}

fn emit_unit(
    unit: &EeSymbol,
    owner_part_id: i32,
    origin_x: f64,
    origin_y: f64,
    use_custom_pin_font: bool,
    font_id_for_text: i32,
    comp: &mut Component,
) {
    let prefix = unit.info.prefix.trim_end_matches('?').to_ascii_uppercase();
    let preserve_source_fill = matches!(prefix.as_str(), "LED" | "D" | "ZD" | "Q" | "R" | "C" | "L" | "F");
    for pin in &unit.pins {
        let mut converted = convert_pin(
            pin,
            owner_part_id,
            origin_x,
            origin_y,
            use_custom_pin_font,
            font_id_for_text,
        );
        if preserve_source_fill {
            converted.color = ALTIUM_BODY_BORDER_BGR;
        }
        comp.pins.push(converted);
    }
    // Chip body rectangle = largest rectangle of a non-passive
    // unit; passive outlines (resistor) and chip-internal
    // rectangles are graphics (AD blue).
    let body_rect = if preserve_source_fill { None } else {
        unit.rectangles.iter().enumerate()
            .max_by(|a, b| (a.1.width * a.1.height)
                .partial_cmp(&(b.1.width * b.1.height))
                .unwrap_or(std::cmp::Ordering::Equal))
            .map(|(i, _)| i)
    };
    for (i, r) in unit.rectangles.iter().enumerate() {
        comp.rectangles.push(convert_rectangle(
            r,
            owner_part_id,
            origin_x,
            origin_y,
            preserve_source_fill,
            body_rect == Some(i),
        ));
    }
    for c in &unit.circles {
        comp.ellipses
            .push(convert_circle(c, owner_part_id, origin_x, origin_y));
    }
    for e in &unit.ellipses {
        comp.ellipses
            .push(convert_ellipse(e, owner_part_id, origin_x, origin_y));
    }
    for p in &unit.polylines {
        if let Some(polygon) = convert_polygon(p, owner_part_id, origin_x, origin_y, preserve_source_fill) {
            comp.polygons.push(polygon);
        } else {
            comp.polylines
                .push(convert_polyline(p, owner_part_id, origin_x, origin_y));
        }
    }
    for arc in &unit.arcs {
        if let Some(a) = convert_arc(arc, owner_part_id, origin_x, origin_y) {
            comp.arcs.push(a);
        } else if let Some(paths) = path_polylines(&arc.raw_path) {
            for points in paths {
                comp.polylines.push(convert_polyline(
                    &EeSymbolPolyline { points, fill: false, fill_color: None, stroke_width: arc.stroke_width }, owner_part_id, origin_x, origin_y,
                ));
            }
        } else {
            eprintln!("[easyeda2altium] warning: invalid or over-complex symbol arc path");
        }
    }
    for text in &unit.texts {
        comp.labels.push(convert_text(text, owner_part_id, origin_x, origin_y, font_id_for_text));
    }
}

fn convert_text(text: &EeSymbolText, owner_part_id: i32, ox: f64, oy: f64, font_id: i32) -> Label {
    let rotation = text.rotation_deg.rem_euclid(360.0);
    let quarter_turn = (rotation / 90.0).round() * 90.0;
    if (quarter_turn - rotation).abs() > 1e-7 {
        eprintln!("[easyeda2altium] warning: symbol text rotation rounded to a 90-degree orientation");
    }
    let column = match text.anchor.as_str() { "middle" => 1, "end" => 2, _ => 0 };
    let row = match text.baseline.as_str() {
        "middle" | "central" => 1,
        "hanging" | "text-before-edge" => 2,
        _ => 0,
    };
    let justification = match row * 3 + column {
        1 => TextJustification::BottomCenter, 2 => TextJustification::BottomRight,
        3 => TextJustification::MiddleLeft, 4 => TextJustification::MiddleCenter,
        5 => TextJustification::MiddleRight, 6 => TextJustification::TopLeft,
        7 => TextJustification::TopCenter, 8 => TextJustification::TopRight,
        _ => TextJustification::BottomLeft,
    };
    Label {
        text: text.text.clone(),
        location: CoordPoint::new(ee_px_to_coord(text.pos_x - ox), -ee_px_to_coord(text.pos_y - oy)),
        font_id, justification, rotation: quarter_turn.rem_euclid(360.0),
        is_hidden: text.is_hidden,
        color: text.color,
        common: with_owner(owner_part_id),
        ..Default::default()
    }
}

/// Font slots belong to the whole library, not an individual component. Reserve
/// the writer's slots 1..3 and deduplicate additional annotation font styles.
pub fn register_symbol_text_fonts(
    library: &mut altium::sch::Library,
    source: &EeSymbol,
    component: &mut Component,
    font_override: Option<&str>,
) {
    let base = if font_override.is_some() { 3 } else { 1 };
    let mut count = library.file_header_parameters.get("FontIdCount")
        .and_then(|value| value.parse::<i32>().ok()).unwrap_or(base).max(base);
    library.file_header_parameters.insert("FontIdCount".into(), count.to_string());
    let texts = std::iter::once(source).chain(source.sub_symbols.iter()).flat_map(|unit| unit.texts.iter());
    for (label, text) in component.labels.iter_mut().zip(texts) {
        let points = text.font_size_mm * 72.0 / 25.4;
        let size = if points.is_finite() && points > 0.0 { points.round().clamp(1.0, 200.0) as i32 } else { 7 };
        if (points - size as f64).abs() > 0.01 {
            eprintln!("[easyeda2altium] warning: symbol annotation font size rounded/clamped to {size}pt");
        }
        let family = font_override.unwrap_or(if text.font_family.is_empty() { "Verdana" } else { &text.font_family });
        let bold = if text.bold { "T" } else { "F" };
        let italic = if text.italic { "T" } else { "F" };
        let existing = ((base+1)..=count).find(|id| {
            let p = &library.file_header_parameters;
            p.get(&format!("Size{id}")) == Some(&size.to_string())
                && p.get(&format!("FontName{id}")).map(String::as_str) == Some(family)
                && p.get(&format!("Bold{id}")).map(String::as_str) == Some(bold)
                && p.get(&format!("Italic{id}")).map(String::as_str) == Some(italic)
        });
        let id = existing.unwrap_or_else(|| {
            count += 1;
            for (key, value) in [("Size", size.to_string()), ("FontName", family.to_string()),
                ("Bold", bold.to_string()), ("Italic", italic.to_string())] {
                library.file_header_parameters.insert(format!("{key}{count}"), value);
            }
            count
        });
        label.font_id = id;
    }
    library.file_header_parameters.insert("FontIdCount".into(), count.to_string());
}

fn convert_pin(
    pin: &EeSymbolPin,
    owner_part_id: i32,
    ox: f64,
    oy: f64,
    use_custom_pin_font: bool,
    font_id_for_text: i32,
) -> Pin {
    let (font_mode, custom_font_id) = if use_custom_pin_font {
        (2, font_id_for_text)
    } else {
        (0, 0)
    };
    // parse_symbol validates the source line; never manufacture a 200-mil
    // stub when decoding fails. Intentional zero-length pins stay zero.
    let length = Coord::from_mils(pin.pin_length * 10.0);
    let orientation = ee_orientation(pin.rotation_deg);
    let connection = CoordPoint::new(
        ee_px_to_coord(pin.pos_x - ox),
        -ee_px_to_coord(pin.pos_y - oy),
    );
    let location = match orientation {
        PinOrientation::Right => CoordPoint::new(connection.x - length, connection.y),
        PinOrientation::Up => CoordPoint::new(connection.x, connection.y - length),
        PinOrientation::Left => CoordPoint::new(connection.x + length, connection.y),
        PinOrientation::Down => CoordPoint::new(connection.x, connection.y + length),
    };
    Pin {
        name: if pin.name.is_empty() {
            None
        } else {
            Some(pin.name.clone())
        },
        designator: if pin.designator.is_empty() {
            None
        } else {
            Some(pin.designator.clone())
        },
        location,
        length,
        // Imported symbols use AD's neutral Passive role. Source roles may
        // label even both ends of a resistor as inputs.
        electrical_type: PinElectricalType::Passive,
        formal_type: 1, // AD normal pin, independent of electrical role or appearance.
        orientation,
        show_name: pin.name_visible && !pin.name.is_empty(),
        show_designator: pin.number_visible && !pin.designator.is_empty(),
        is_hidden: !pin.is_displayed,
        symbol_inner_edge: if pin.is_clock { 3 } else { 0 },
        symbol_outer_edge: if pin.is_inverted { 1 } else { 0 },
        designator_font_mode: font_mode,
        designator_custom_font_id: custom_font_id,
        name_font_mode: font_mode,
        name_custom_font_id: custom_font_id,
        common: with_owner(owner_part_id),
        ..Default::default()
    }
}

fn convert_rectangle(
    r: &EeSymbolRectangle,
    owner_part_id: i32,
    ox: f64,
    oy: f64,
    _preserve_source_fill: bool,
    is_body: bool,
) -> Rectangle {
    let lx_ee = ee_px_to_coord(r.pos_x - ox);
    let ty_ee = -ee_px_to_coord(r.pos_y - oy);
    let rx_ee = ee_px_to_coord(r.pos_x - ox + r.width);
    let by_ee = -ee_px_to_coord(r.pos_y - oy + r.height);
    let lx = lx_ee.min(rx_ee);
    let rx = lx_ee.max(rx_ee);
    let by = by_ee.min(ty_ee);
    let ty = by_ee.max(ty_ee);
    Rectangle {
        corner1: CoordPoint::new(lx, by),
        corner2: CoordPoint::new(rx, ty),
        is_filled: if is_body { true } else { r.fill },
        is_transparent: false,
        color: if is_body { ALTIUM_BODY_BORDER_BGR } else { AD_GRAPHIC_BLUE_BGR },
        fill_color: if is_body {
            ALTIUM_BODY_FILL_BGR
        } else {
            graphic_fill(r.fill_color).unwrap_or(AD_GRAPHIC_BLUE_BGR)
        },
        line_width: source_stroke_coord(r.stroke_width),
        line_style: 0,
        common: with_owner(owner_part_id),
    }
}

fn convert_circle(c: &EeSymbolCircle, owner_part_id: i32, ox: f64, oy: f64) -> Ellipse {
    Ellipse {
        center: CoordPoint::new(
            ee_px_to_coord(c.center_x - ox),
            -ee_px_to_coord(c.center_y - oy),
        ),
        radius_x: ee_px_to_coord(c.radius),
        radius_y: ee_px_to_coord(c.radius),
        is_filled: c.fill,
        color: AD_GRAPHIC_BLUE_BGR,
        line_width: source_stroke_index(c.stroke_width),
        fill_color: AD_GRAPHIC_BLUE_BGR,
        common: with_owner(owner_part_id),
        ..Default::default()
    }
}

fn convert_ellipse(e: &EeSymbolEllipse, owner_part_id: i32, ox: f64, oy: f64) -> Ellipse {
    Ellipse {
        center: CoordPoint::new(
            ee_px_to_coord(e.center_x - ox),
            -ee_px_to_coord(e.center_y - oy),
        ),
        radius_x: ee_px_to_coord(e.radius_x),
        radius_y: ee_px_to_coord(e.radius_y),
        is_filled: e.fill,
        color: AD_GRAPHIC_BLUE_BGR,
        line_width: source_stroke_index(e.stroke_width),
        fill_color: AD_GRAPHIC_BLUE_BGR,
        common: with_owner(owner_part_id),
        ..Default::default()
    }
}

fn convert_polyline(p: &EeSymbolPolyline, owner_part_id: i32, ox: f64, oy: f64) -> Polyline {
    let vertices = p
        .points
        .iter()
        .map(|&(x, y)| CoordPoint::new(ee_px_to_coord(x - ox), -ee_px_to_coord(y - oy)))
        .collect();
    Polyline {
        vertices,
        color: AD_GRAPHIC_BLUE_BGR,
        line_width: source_stroke_index(p.stroke_width),
        common: with_owner(owner_part_id),
        ..Default::default()
    }
}

fn convert_polygon(
    polyline: &EeSymbolPolyline,
    owner_part_id: i32,
    origin_x: f64,
    origin_y: f64,
    preserve_source_fill: bool,
) -> Option<Polygon> {
    let is_closed = polyline.points.len() >= 4
        && polyline.points.first() == polyline.points.last();
    if !polyline.fill && !is_closed {
        return None;
    }
    let points = if is_closed {
        &polyline.points[..polyline.points.len() - 1]
    } else {
        &polyline.points[..]
    };
    if points.len() < 3 {
        return None;
    }
    // Passive polygons (arrow/diode) and explicitly graphic-filled
    // polygons are AD blue; a neutral-filled non-passive closed
    // outline is a body shape (opamp/logic) and stays body-governed.
    let graphic = preserve_source_fill || graphic_fill(polyline.fill_color).is_some();
    Some(Polygon {
        vertices: points
            .iter()
            .map(|&(point_x, point_y)| {
                CoordPoint::new(
                    ee_px_to_coord(point_x - origin_x),
                    -ee_px_to_coord(point_y - origin_y),
                )
            })
            .collect(),
        color: if graphic { AD_GRAPHIC_BLUE_BGR } else { ALTIUM_BODY_BORDER_BGR },
        line_width: source_stroke_index(polyline.stroke_width),
        fill_color: if graphic { AD_GRAPHIC_BLUE_BGR } else { ALTIUM_BODY_FILL_BGR },
        is_filled: !preserve_source_fill || polyline.fill,
        is_transparent: false,
        common: with_owner(owner_part_id),
        ..Default::default()
    })
}

fn convert_arc(arc: &EeSymbolArc, owner_part_id: i32, ox: f64, oy: f64) -> Option<Arc> {
    let geometry = single_arc(&arc.raw_path)?.geometry()?;
    let (start_angle, end_angle) = geometry.altium_angles()?;
    Some(Arc {
        center: CoordPoint::new(ee_px_to_coord(geometry.center.0 - ox), -ee_px_to_coord(geometry.center.1 - oy)),
        radius: ee_px_to_coord(geometry.rx),
        start_angle,
        end_angle,
        color: AD_GRAPHIC_BLUE_BGR,
        line_width: source_stroke_index(arc.stroke_width),
        common: with_owner(owner_part_id),
        ..Default::default()
    })
}

fn make_parameter(name: &str, value: &str, font_id: i32) -> Parameter {
    Parameter {
        name: name.to_string(),
        value: value.to_string(),
        is_visible: false,
        font_id,
        common: PrimitiveCommon {
            owner_part_id: -1,
            is_not_accessible: true,
            ..Default::default()
        },
        ..Default::default()
    }
}

pub(crate) fn make_implementation(footprint_name: &str) -> Implementation {
    Implementation {
        model_name: Some(footprint_name.to_string()),
        model_type: Some("PCBLIB".to_string()),
        data_file_kinds: vec!["PCBLib".to_string()],
        data_file_entities: vec![footprint_name.to_string()],
        is_current: true,
        ..Default::default()
    }
}

// AD TSize includes ZeroSize=0. Source strokes must not accidentally become
// zero-width display hairlines. Preserve their relative small/medium/large class.
fn source_stroke_index(width:f64)->i32 {if width.is_finite()&&width>2.0{3}else if width>1.0{2}else{1}}
fn source_stroke_coord(width:f64)->Coord {Coord::from_mils(match source_stroke_index(width){3=>4.0,2=>2.0,_=>1.0})}

fn ee_orientation(rotation_deg: i32) -> PinOrientation {
    match ((rotation_deg % 360 + 360) % 360) / 90 {
        0 => PinOrientation::Right,
        1 => PinOrientation::Up,
        2 => PinOrientation::Left,
        _ => PinOrientation::Down,
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    use crate::easyeda::types::EePinElectrical;

    #[test]
    fn easyeda_pin_directions_point_away_from_symbol_body() {
        assert!(matches!(ee_orientation(0), PinOrientation::Right));
        assert!(matches!(ee_orientation(90), PinOrientation::Up));
        assert!(matches!(ee_orientation(180), PinOrientation::Left));
        assert!(matches!(ee_orientation(270), PinOrientation::Down));
    }

    #[test]
    fn converted_pin_uses_source_length() {
        let source = EeSymbolPin {
            electrical: EePinElectrical::Input,
            designator: "1".to_string(),
            pos_x: 360.0,
            pos_y: 270.0,
            rotation_deg: 180,
            name: "OFFSET N1".to_string(),
            pin_length: 10.0,
            is_displayed: true,
            name_visible: true,
            number_visible: true,
            is_inverted: false,
            is_clock: false,
        };
        let converted = convert_pin(&source, 1, 0.0, 0.0, false, 1);
        assert_eq!(converted.length, Coord::from_mils(100.0));
        assert!(matches!(converted.orientation, PinOrientation::Left));
        assert_eq!(converted.location.x, ee_px_to_coord(370.0));
    }

    #[test]
    fn imported_pins_use_the_passive_role_instead_of_source_direction() {
        for (i, electrical) in [
            EePinElectrical::Input,
            EePinElectrical::Output,
            EePinElectrical::Bidirectional,
            EePinElectrical::Power,
            EePinElectrical::Unspecified,
        ].into_iter().enumerate() {
            let source = EeSymbolPin {
                electrical,
                designator: (i + 1).to_string(),
                pos_x: 360.0,
                pos_y: 270.0,
                rotation_deg: 180,
                name: "PIN".to_string(),
                pin_length: 10.0,
                is_displayed: true,
                name_visible: true,
                number_visible: true,
                is_inverted: false,
                is_clock: false,
            };
            let pin = convert_pin(&source, 1, 0.0, 0.0, false, 1);
            assert_eq!(pin.electrical_type, PinElectricalType::Passive);
            assert_eq!(pin.designator.as_deref(), Some(source.designator.as_str()));
        }
    }

    #[test]
    fn wire_connection_stays_at_source_endpoint_in_all_four_directions() {
        for rotation in [0, 90, 180, 270, -90, 450] {
            let source = EeSymbolPin {
                electrical: EePinElectrical::Unspecified,
                designator: "1".to_string(),
                pos_x: 380.0,
                pos_y: 290.0,
                rotation_deg: rotation,
                name: "K".to_string(),
                pin_length: 10.0,
                is_displayed: true,
            name_visible: true,
            number_visible: true,
                is_inverted: false,
                is_clock: false,
            };
            let converted = convert_pin(&source, 1, 400.0, 290.0, false, 1);
            let endpoint = match converted.orientation {
                PinOrientation::Right => CoordPoint::new(converted.location.x + converted.length, converted.location.y),
                PinOrientation::Up => CoordPoint::new(converted.location.x, converted.location.y + converted.length),
                PinOrientation::Left => CoordPoint::new(converted.location.x - converted.length, converted.location.y),
                PinOrientation::Down => CoordPoint::new(converted.location.x, converted.location.y - converted.length),
            };
            assert_eq!(endpoint, CoordPoint::new(Coord::from_mils(-200.0), Coord::from_mils(0.0)));
        }
    }

    #[test]
    fn closed_symbol_outline_uses_filled_body_style() {
        let outline = EeSymbolPolyline {
            stroke_width: 1.0,
            points: vec![(380.0, 330.0), (420.0, 310.0), (380.0, 290.0), (380.0, 330.0)],
            fill: false,
            fill_color: None,
        };
        let converted = convert_polygon(&outline, 1, 0.0, 0.0, false).unwrap();
        assert_eq!(converted.vertices.len(), 3);
        assert_eq!(converted.color, 0x80);
        assert_eq!(converted.fill_color, 0x00B0_FFFF);
        assert!(converted.is_filled);
    }

    #[test]
    fn graphic_arrow_fill_is_ad_blue_not_source_or_body() {
        // local.56 (Sato): arrow/diode border and fill are AD
        // blue by convention, not the source color (source may
        // be red/maroon) and not the body yellow.
        let arrow = EeSymbolPolyline {
            stroke_width: 1.0,
            points: vec![(380.0, 330.0), (420.0, 310.0), (380.0, 290.0), (380.0, 330.0)],
            fill: true,
            fill_color: Some(0x00FF_0000), // #0000FF as BGR
        };
        let converted = convert_polygon(&arrow, 1, 0.0, 0.0, true).unwrap();
        assert!(converted.is_filled);
        assert_eq!(converted.color, AD_GRAPHIC_BLUE_BGR);
        assert_eq!(converted.fill_color, AD_GRAPHIC_BLUE_BGR);
        // Red source fill also becomes AD blue, not source red.
        let red = EeSymbolPolyline { fill_color: Some(0x0000_00FF), ..arrow.clone() };
        let converted = convert_polygon(&red, 1, 0.0, 0.0, true).unwrap();
        assert_eq!(converted.color, AD_GRAPHIC_BLUE_BGR);
        assert_eq!(converted.fill_color, AD_GRAPHIC_BLUE_BGR);
        // Neutral source fill is body-governed, not graphic.
        let body = EeSymbolPolyline { fill_color: Some(0x00FF_FFFF), ..arrow };
        let converted = convert_polygon(&body, 1, 0.0, 0.0, false).unwrap();
        assert_eq!(converted.fill_color, ALTIUM_BODY_FILL_BGR);
    }

    #[test]
    fn border_stroke_record_is_emitted_above_pins() {
        // local.58/60 (Sato): exactly two layers -- filled body
        // rectangle first (pin names above the fill), pins next,
        // one unfilled border polyline drawn last (record stream
        // closes with it, stroke over the pin lines).
        let mut symbol = EeSymbol::default();
        symbol.info.name = "MT9700".to_string();
        symbol.info.prefix = "U?".to_string();
        symbol.bbox = crate::easyeda::types::EeBbox { x: 400.0, y: 300.0, width: 102.0, height: 40.4 };
        symbol.rectangles.push(EeSymbolRectangle {
            stroke_width: 1.0, pos_x: 370.0, pos_y: 280.0,
            width: 60.0, height: 40.0, fill: false, fill_color: None,
        });
        symbol.pins.push(EeSymbolPin {
            electrical: EePinElectrical::Unspecified,
            designator: "1".to_string(), pos_x: 350.0, pos_y: 290.0,
            rotation_deg: 180, name: "VOUTX".to_string(), pin_length: 20.0,
            is_displayed: true, name_visible: true, number_visible: true,
            is_inverted: false, is_clock: false,
        });
        let comp = convert_symbol(&symbol, &[], false);
        let mut library = altium::sch::Library::default();
        library.components.push(comp);
        let bytes = library.to_bytes().unwrap();
        let find_all = |needle: &[u8]| bytes.windows(needle.len())
            .enumerate().filter(|(_, w)| *w == needle).map(|(i, _)| i).collect::<Vec<_>>();
        let rects = find_all(b"RECORD=14");
        let borders = find_all(b"RECORD=6");
        let pin = find_all(b"VOUTX");
        assert_eq!(rects.len(), 1, "only the fill rectangle");
        assert_eq!(borders.len(), 1, "only the border polyline");
        assert!(!pin.is_empty());
        assert!(rects[0] < pin[0], "filled body before pins, pin names above fill");
        assert!(borders[0] > pin[0], "border above pins");
        // Border record is last: after every parameter record too.
        let params = find_all(b"RECORD=41");
        assert!(params.iter().all(|&at| borders[0] > at), "border drawn last");
        // Read back: one fill rectangle, one closed unfilled border
        // polyline tracing its perimeter, same color.
        let parsed = altium::sch::Library::from_bytes(bytes).unwrap();
        let rects = &parsed.components[0].rectangles;
        assert_eq!(rects.len(), 1);
        assert!(!rects[0].is_transparent && rects[0].is_filled);
        let border = &parsed.components[0].polylines;
        assert_eq!(border.len(), 1);
        assert_eq!(border[0].vertices.len(), 5);
        assert_eq!(border[0].vertices.first(), border[0].vertices.last());
        assert_eq!(border[0].color, rects[0].color);
        assert!(border[0].common.index_in_sheet > rects[0].common.index_in_sheet);
        // Rewriting (unified-library placement) must not grow boxes:
        // local.54-57 doubled them on every rewrite, Sato saw four.
        for _ in 0..2 {
            let again = altium::sch::Library::from_bytes(parsed.to_bytes().unwrap()).unwrap();
            assert_eq!(again.components[0].rectangles.len(), 1);
            assert_eq!(again.components[0].polylines.len(), 1);
        }
        // local.57: pin keeps original length into the border,
        // connection point unchanged
        // (rect left edge x=-300mil, connection x=-500mil).
        let pin = &parsed.components[0].pins[0];
        assert_eq!(pin.location, CoordPoint::mils(-300.0, 100.0));
        assert_eq!(pin.length, Coord::from_mils(200.0));
    }

    #[test]
    fn diode_and_mosfet_filled_first_outlines_after_pins() {
        // local.60 (Sato): filled shapes first, then pins, then
        // lines / unfilled outlines last -- "凡是你要填充的都先画
        // 再画引脚最后再用线画一个边框或者用无填充的多边形".
        // local.59 (pins first, all graphics after) let the chip
        // body fill cover pin names. Filled body rectangle, diode
        // triangle (polygon), filled ellipse/pie go before the
        // pins; originally unfilled graphics (MOSFET polyline,
        // cathode line, arc) after the pins; filled polygon/
        // ellipse/pie also get an unfilled outline copy in the
        // closing segment; the body border polyline still closes
        // the stream last. Rewriting must not double the outlines.
        use altium::sch::{Arc, Component, Ellipse, Library, Line, Pie, Pin, Polygon, Polyline, Rectangle};
        let mut comp = Component::new("DIODE_MOS".to_string());
        comp.pins.push(Pin {
            name: Some("PINNAME60".to_string()),
            designator: Some("1".to_string()),
            location: CoordPoint::mils(-200.0, 0.0),
            length: Coord::from_mils(200.0),
            show_name: true,
            show_designator: true,
            common: with_owner(1),
            ..Default::default()
        });
        comp.rectangles.push(Rectangle {
            corner1: CoordPoint::mils(-100.0, -100.0),
            corner2: CoordPoint::mils(100.0, 100.0),
            is_filled: true,
            common: with_owner(1),
            ..Default::default()
        });
        comp.polygons.push(Polygon {
            vertices: vec![CoordPoint::mils(-50.0, -50.0), CoordPoint::mils(50.0, 0.0), CoordPoint::mils(-50.0, 50.0)],
            is_filled: true,
            common: with_owner(1),
            ..Default::default()
        });
        comp.polylines.push(Polyline {
            vertices: vec![CoordPoint::mils(0.0, -80.0), CoordPoint::mils(0.0, 80.0)],
            common: with_owner(1),
            ..Default::default()
        });
        comp.lines.push(Line {
            start: CoordPoint::mils(50.0, -50.0),
            end: CoordPoint::mils(50.0, 50.0),
            common: with_owner(1),
            ..Default::default()
        });
        comp.arcs.push(Arc {
            center: CoordPoint::mils(0.0, 0.0),
            radius: Coord::from_mils(60.0),
            common: with_owner(1),
            ..Default::default()
        });
        comp.ellipses.push(Ellipse {
            center: CoordPoint::mils(0.0, 0.0),
            radius_x: Coord::from_mils(30.0),
            radius_y: Coord::from_mils(30.0),
            is_filled: true,
            common: with_owner(1),
            ..Default::default()
        });
        comp.pies.push(Pie {
            center: CoordPoint::mils(0.0, 0.0),
            radius: Coord::from_mils(40.0),
            start_angle: 0.0,
            end_angle: 90.0,
            is_filled: true,
            common: with_owner(1),
            ..Default::default()
        });
        let mut library = Library::default();
        library.components.push(comp);
        let bytes = library.to_bytes().unwrap();
        let find_all = |needle: &[u8]| bytes.windows(needle.len())
            .enumerate().filter(|(_, w)| *w == needle).map(|(i, _)| i).collect::<Vec<_>>();
        let pin = find_all(b"PINNAME60")[0];
        // RECORD=6 twice: MOSFET polyline after pins, border last.
        // RECORD=7/8/9 twice each: filled shape before pins,
        // unfilled outline copy in the closing segment.
        let polylines = find_all(b"RECORD=6");
        assert_eq!(polylines.len(), 2, "graphic polyline plus border polyline");
        let border = polylines[1];
        for (label, at) in [
            ("fill rectangle", find_all(b"RECORD=14")[0]),
            ("filled diode polygon", find_all(b"RECORD=7")[0]),
            ("filled ellipse", find_all(b"RECORD=8")[0]),
            ("filled pie", find_all(b"RECORD=9")[0]),
        ] {
            assert!(at < pin, "{label} written before pins, pin names above fill");
        }
        for (label, at) in [
            ("mosfet polyline", polylines[0]),
            ("arc", find_all(b"RECORD=12")[0]),
            ("cathode line", find_all(b"RECORD=13")[0]),
            ("polygon outline copy", find_all(b"RECORD=7")[1]),
            ("ellipse outline copy", find_all(b"RECORD=8")[1]),
            ("pie outline copy", find_all(b"RECORD=9")[1]),
        ] {
            assert!(pin < at, "{label} written after pins, stroke over pin lines");
            assert!(at < border, "{label} before border drawn last");
        }
        assert_eq!(find_all(b"RECORD=7").len(), 2, "one filled polygon + one outline");
        assert_eq!(find_all(b"RECORD=8").len(), 2, "one filled ellipse + one outline");
        assert_eq!(find_all(b"RECORD=9").len(), 2, "one filled pie + one outline");
        // IndexInSheet follows the same order on read-back: four
        // filled shapes take slots 0-3, the pin slot 4, unfilled
        // graphics above it, outlines higher, border highest.
        let mut parsed = Library::from_bytes(bytes).unwrap();
        for round in 0..3 {
            let c = &parsed.components[0];
            assert_eq!(c.rectangles.len(), 1, "round {round}: one fill rectangle");
            assert_eq!(c.polylines.len(), 2, "round {round}: polyline + border, no growth");
            assert_eq!(c.polygons.len(), 2, "round {round}: filled + outline, no doubling");
            assert_eq!(c.ellipses.len(), 2, "round {round}: filled + outline, no doubling");
            assert_eq!(c.pies.len(), 2, "round {round}: filled + outline, no doubling");
            assert_eq!(c.polygons.iter().filter(|p| p.is_filled && !p.is_transparent).count(), 1);
            assert_eq!(c.polygons.iter().filter(|p| !p.is_filled && p.is_transparent).count(), 1);
            let filled_index = |filled: bool, index: i32| (filled, index);
            let rect = filled_index(c.rectangles[0].is_filled, c.rectangles[0].common.index_in_sheet);
            assert!(rect.0 && rect.1 < 4, "fill rectangle below pin slot 4");
            let poly_filled = c.polygons.iter().find(|p| p.is_filled).unwrap();
            let poly_outline = c.polygons.iter().find(|p| !p.is_filled).unwrap();
            assert!(poly_filled.common.index_in_sheet < 4, "filled polygon below pins");
            assert!(poly_outline.common.index_in_sheet > 4, "outline copy above pins");
            assert!(c.lines[0].common.index_in_sheet > 4, "cathode line above pins");
            assert!(c.arcs[0].common.index_in_sheet > 4, "arc above pins");
            let border_index = c.polylines.iter().map(|p| p.common.index_in_sheet).max().unwrap();
            assert!(border_index > poly_outline.common.index_in_sheet, "border highest");
            // Rewrite (unified-library placement): outline copies
            // are recognised and collapse, counts stay put.
            parsed = Library::from_bytes(parsed.to_bytes().unwrap()).unwrap();
        }
    }

    #[test]
    fn legacy_duplicate_boxes_collapse_to_two_layers() {
        // local.58: a symbol written by local.54-57 and rewritten by
        // the unified library carries fill + three transparent border
        // copies (Sato's four boxes). One rewrite collapses it to
        // fill rectangle + border polyline; rounded bodies collapse
        // to fill + one transparent stroke copy. Both stay stable.
        use altium::sch::{Component, Library, Rectangle, RoundedRectangle};
        let fill = Rectangle {
            corner1: CoordPoint::mils(-300.0, -200.0),
            corner2: CoordPoint::mils(300.0, 200.0),
            is_filled: true,
            common: with_owner(1),
            ..Default::default()
        };
        let mut comp = Component::new("LEGACY".to_string());
        comp.rectangles.push(fill.clone());
        for _ in 0..3 {
            let mut copy = fill.clone();
            copy.is_transparent = true;
            copy.is_filled = false;
            comp.rectangles.push(copy);
        }
        let rounded = RoundedRectangle {
            corner1: CoordPoint::mils(-300.0, -200.0),
            corner2: CoordPoint::mils(300.0, 200.0),
            corner_radius_x: Coord::from_mils(20.0),
            corner_radius_y: Coord::from_mils(20.0),
            is_filled: true,
            common: with_owner(1),
            ..Default::default()
        };
        let mut rounded_comp = Component::new("ROUNDED".to_string());
        rounded_comp.rounded_rectangles.push(rounded.clone());
        let mut copy = rounded.clone();
        copy.is_transparent = true;
        copy.is_filled = false;
        rounded_comp.rounded_rectangles.push(copy.clone());
        rounded_comp.rounded_rectangles.push(copy);
        let mut library = Library::default();
        library.components.push(comp);
        library.components.push(rounded_comp);
        for _ in 0..2 {
            library = Library::from_bytes(library.to_bytes().unwrap()).unwrap();
            assert_eq!(library.components[0].rectangles.len(), 1);
            assert_eq!(library.components[0].polylines.len(), 1);
            assert_eq!(library.components[1].rounded_rectangles.len(), 2);
            assert_eq!(library.components[1].rounded_rectangles.iter()
                .filter(|r| r.is_transparent && !r.is_filled).count(), 1);
        }
    }

    #[test]
    fn rectangle_keeps_source_body_bounds() {
        let source = EeSymbolRectangle {
            stroke_width: 1.0,
            pos_x: 380.0,
            pos_y: 290.0,
            width: 80.0,
            height: 80.0,
            fill: false,
            fill_color: None,
        };
        let converted = convert_rectangle(&source, 1, 0.0, 0.0, false, true);
        assert_eq!(converted.corner1.x, ee_px_to_coord(380.0));
        assert_eq!(converted.corner2.x, ee_px_to_coord(460.0));
        assert_eq!(converted.color, 0x80);
        assert_eq!(converted.fill_color, ALTIUM_BODY_FILL_BGR);
        assert!(converted.is_filled);
        // Resistor outline: AD blue border, no fill.
        let converted = convert_rectangle(&source, 1, 0.0, 0.0, true, false);
        assert_eq!(converted.color, AD_GRAPHIC_BLUE_BGR);
        assert!(!converted.is_filled);
    }
}

fn with_owner(owner_part_id: i32) -> PrimitiveCommon {
    PrimitiveCommon {
        owner_part_id,
        is_not_accessible: true,
        ..Default::default()
    }
}

fn ee_px_to_coord(px: f64) -> Coord {
    Coord::from_mils(px * 10.0)
}

fn builtin_parameters(ee: &EeSymbol) -> Vec<(String, String)> {
    let mut v = Vec::new();
    if !ee.info.value.trim().is_empty() {
        v.push(("Value".to_string(), ee.info.value.trim().to_owned()));
    } else if matches!(ee.info.prefix.trim_end_matches('?').to_ascii_uppercase().as_str(), "R" | "C" | "L") {
        v.push(("Value".to_string(), ee.info.name.clone()));
    }
    if !ee.info.manufacturer.is_empty() {
        v.push(("Manufacturer".to_string(), ee.info.manufacturer.clone()));
    }
    if !ee.info.mpn.is_empty() {
        v.push(("MPN".to_string(), ee.info.mpn.clone()));
        v.push(("Manufacturer Part".to_string(), ee.info.mpn.clone()));
    }
    if !ee.info.lcsc_id.is_empty() {
        v.push(("LCSC Part".to_string(), ee.info.lcsc_id.clone()));
    }
    if !ee.info.datasheet.is_empty() {
        v.push(("Datasheet".to_string(), ee.info.datasheet.clone()));
    }
    if !ee.info.keywords.is_empty() {
        v.push(("Keywords".to_string(), ee.info.keywords.clone()));
    }
    v
}


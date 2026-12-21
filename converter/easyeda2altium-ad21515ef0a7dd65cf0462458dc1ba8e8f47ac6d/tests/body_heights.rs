use std::path::PathBuf;

use altium::{coord::Coord, pcb, sch};
use easyeda2altium::{
    convert::convert_footprint,
    easyeda::types::*,
    unified_library::{merge, Input, Request},
};

const STEP: &str = "ISO-10303-21;\nHEADER;\nENDSEC;\nDATA;\n\
    #900=(LENGTH_UNIT() NAMED_UNIT(*) SI_UNIT(.MILLI.,.METRE.));\n\
    #901=ADVANCED_BREP_SHAPE_REPRESENTATION('sample',(),#900);\n\
    #1=CARTESIAN_POINT('',(-2.0,-1.0,0.0));\n\
    #2=CARTESIAN_POINT('',(2.0,1.0,1.4));\n\
    #3=CARTESIAN_POINT('',(0.0,0.0,1.4));\n\
    #4=VERTEX_POINT('',#1);#5=VERTEX_POINT('',#2);#6=VERTEX_POINT('',#3);\n\
    ENDSEC;\nEND-ISO-10303-21;\n";

#[test]
fn converted_body_carries_prism_heights_and_a_drawable_outline() {
    // Two pads on one row and no silk: the outline must still have area,
    // and the body prism must span standoff 0 to overall 1.4 mm instead
    // of the old degenerate 0/0 that AD did not draw in 2D.
    let mut source = EeFootprint::default();
    source.info.name = "X".into();
    for (number, center_x) in [("1", -40.0), ("2", 40.0)] {
        source.pads.push(EeFootprintPad {
            layer_id: 1,
            number: number.into(),
            center_x,
            width: 20.0,
            height: 20.0,
            ..Default::default()
        });
    }
    source.model_3d = Some(Ee3dModel {
        uuid: "1234567890abcdef1234567890abcdef".into(),
        body_standoff_mm: Some(0.0),
        body_overall_mm: Some(1.4),
        ..Default::default()
    });
    let component = convert_footprint(&source).unwrap();
    let body = &component.component_bodies[0];
    assert_eq!(body.layer, easyeda2altium::body_layers::TOP);
    assert_eq!(body.standoff_height, Coord::ZERO);
    assert_eq!(body.overall_height, Coord::from_mm(1.4));
    assert_eq!(component.height, Coord::from_mm(1.4));
    let (mut min_y, mut max_y) = (i32::MAX, i32::MIN);
    for point in &body.outline {
        min_y = min_y.min(point.y.to_raw());
        max_y = max_y.max(point.y.to_raw());
    }
    assert!(max_y > min_y, "outline must not collapse to a line");

    // The heights survive serialization in the form AD reads.
    let mut library = pcb::Library::default();
    easyeda2altium::body_layers::configure(&mut library);
    library.components.push(component);
    let bytes = library.to_bytes().unwrap();
    let text = String::from_utf8_lossy(&bytes);
    assert!(text.contains("STANDOFFHEIGHT=0mil"), "standoff written");
    assert!(text.contains("OVERALLHEIGHT=55.1181mil"), "overall written");
    let parsed = pcb::Library::from_bytes(bytes).unwrap();
    let read_body = &parsed.components[0].component_bodies[0];
    assert_eq!(read_body.standoff_height, Coord::ZERO);
    assert_eq!(read_body.overall_height, Coord::from_mm(1.4));
    assert_eq!(parsed.components[0].height, Coord::from_mm(1.4));
}

#[test]
fn merge_repairs_zero_height_bodies_from_embedded_step() {
    // An already-downloaded library from before the height fix: body
    // prism 0/0, DZ already baked to 0, geometry underside on the board.
    // Merging (every placement) must restore the prism from the STEP so
    // the cached part shows its 2D outline without a cache clear.
    let root = std::env::temp_dir().join(format!(
        "ls-body-heights-{}-{}",
        std::process::id(),
        std::time::SystemTime::now()
            .duration_since(std::time::UNIX_EPOCH)
            .unwrap()
            .as_nanos()
    ));
    std::fs::create_dir_all(&root).unwrap();
    let source_base: PathBuf = root.join("old");
    let mut pcb_library = pcb::Library::default();
    let mut component = pcb::Component::new("X");
    component.component_bodies.push(pcb::primitives::ComponentBody {
        model_id: Some("1234567890abcdef1234567890abcdef".into()),
        model_embed: true,
        ..Default::default()
    });
    // A body without an embedded STEP model is not invented a height.
    let mut plain = pcb::Component::new("Y");
    plain.component_bodies.push(pcb::primitives::ComponentBody {
        model_embed: false,
        ..Default::default()
    });
    pcb_library.components.push(component);
    pcb_library.components.push(plain);
    pcb_library.models.push(pcb::Model3d {
        id: "1234567890abcdef1234567890abcdef".into(),
        name: "sample.step".into(),
        is_embedded: true,
        model_source: "Undefined".into(),
        step_data: STEP.into(),
        ..Default::default()
    });
    let mut sch_library = sch::Library::default();
    sch_library.components.push(sch::Component::new("X"));
    sch_library.components.push(sch::Component::new("Y"));
    std::fs::write(
        source_base.with_extension("PcbLib"),
        pcb_library.to_bytes().unwrap(),
    )
    .unwrap();
    std::fs::write(
        source_base.with_extension("SchLib"),
        sch_library.to_bytes().unwrap(),
    )
    .unwrap();

    let output = root.join("merged");
    merge(
        &Request {
            model_namespace: "aabbccddeeff00112233445566778899".into(),
            entries: vec![Input {
                code: None,
                symbol_name: None,
                symbol_alias: None,
                footprint_name: None,
                footprint_alias: None,
                symbol_path: source_base
                    .with_extension("SchLib")
                    .to_string_lossy()
                    .into(),
                footprint_path: source_base
                    .with_extension("PcbLib")
                    .to_string_lossy()
                    .into(),
                footprint_content_hash: None,designator: None,
            }],
        },
        &output,
    )
    .unwrap();
    let merged = pcb::Library::from_bytes(
        std::fs::read(output.with_extension("PcbLib")).unwrap(),
    )
    .unwrap();
    let repaired = merged
        .components
        .iter()
        .find(|component| component.name == "X")
        .unwrap();
    let body = &repaired.component_bodies[0];
    assert_eq!(body.layer, easyeda2altium::body_layers::TOP);
    assert_eq!(body.standoff_height, Coord::ZERO);
    assert_eq!(body.overall_height, Coord::from_mm(1.4));
    assert_eq!(repaired.height, Coord::from_mm(1.4));
    let plain = merged
        .components
        .iter()
        .find(|component| component.name == "Y")
        .unwrap();
    assert_eq!(plain.component_bodies[0].overall_height, Coord::ZERO);
    std::fs::remove_dir_all(root).unwrap();
}

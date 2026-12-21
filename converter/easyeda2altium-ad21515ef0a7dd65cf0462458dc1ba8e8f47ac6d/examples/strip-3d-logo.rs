// Local prototype utility: strip the LCEDA/EasyEDA logo from a STEP file.
// Usage: cargo run --example strip-3d-logo -- <in.step> <out.step>
use easyeda2altium::convert::model3d::{normalize_step, validate_step};
use easyeda2altium::convert::step_logo::strip_easyeda_logos;

fn main() {
    let args: Vec<String> = std::env::args().collect();
    let (input, output) = (&args[1], &args[2]);
    let raw = std::fs::read(input).expect("read input STEP");
    let raw = normalize_step(&raw).expect("normalize STEP");
    validate_step(&raw).expect("validate STEP");
    match strip_easyeda_logos(&raw) {
        Some((clean, report)) => {
            validate_step(&clean).expect("validate cleaned STEP");
            std::fs::write(output, &clean).expect("write output STEP");
            println!("removed solids={} merged13={} merged5={} faces={}; {} -> {} bytes",
                report.removed_solids, report.removed_merged_13_groups,
                report.removed_merged_5_groups, report.removed_faces,
                raw.len(), clean.len());
        }
        None => {
            std::fs::write(output, &raw).expect("write output STEP");
            println!("logo not removed; original written unchanged");
        }
    }
}

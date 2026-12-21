use easyeda2altium::{convert::convert_symbol,easyeda::parser::parse_symbol};
use serde_json::{json,Value};
fn convert(parameters:Value)->altium::sch::Component {
    let source=json!({"lcsc":{"number":"C1"},"dataStr":{"head":{"x":0,"y":0,"c_para":parameters},"shape":[]}});
    convert_symbol(&parse_symbol(&source).unwrap(),&[],false)
}
fn convert_with_description(parameters:Value,description:&str)->altium::sch::Component {
    let source=json!({"lcsc":{"number":"C1"},"description":description,"dataStr":{"head":{"x":0,"y":0,"c_para":parameters},"shape":[]}});
    convert_symbol(&parse_symbol(&source).unwrap(),&[],false)
}
fn parameter<'a>(component:&'a altium::sch::Component,name:&str)->&'a str {
    &component.parameters.iter().find(|p|p.name==name).unwrap().value
}
#[test]
fn electrical_value_and_manufacturer_part_remain_distinct_after_library_roundtrip(){
    for (prefix,value,mpn) in [("R?","10kΩ","0603WAF1002T5E"),("C?","100nF","CC0603KRX7R9BB104"),("L?","4.7uH","NR3015T4R7M")] {
        let component=convert(json!({"name":"SOURCE_NAME","pre":prefix,"Value":value,"Manufacturer":"VENDOR","Manufacturer Part":mpn}));
        assert_eq!(parameter(&component,"Comment"),value);
        assert_eq!(parameter(&component,"Value"),value);
        assert_eq!(parameter(&component,"Manufacturer Part"),mpn);
        let mut library=altium::sch::Library::default();library.components.push(component);
        let read=altium::sch::Library::from_bytes(library.to_bytes().unwrap()).unwrap();
        assert_eq!(parameter(&read.components[0],"Comment"),value);
        assert_eq!(parameter(&read.components[0],"Value"),value);
    }
}
#[test]
fn lowercase_value_is_preserved_and_missing_values_use_source_identity(){
    let component=convert(json!({"name":"R0603","pre":"R?","value":"0Ω","Manufacturer Part":"PART0"}));
    assert_eq!(parameter(&component,"Comment"),"0Ω");
    let resistor=convert(json!({"name":"10kΩ","pre":"R?","Manufacturer Part":"PART10K"}));
    assert_eq!(parameter(&resistor,"Comment"),"10kΩ");assert_eq!(parameter(&resistor,"Value"),"10kΩ");
    let ic=convert(json!({"name":"OPAMP","pre":"U?","Manufacturer Part":"LM358"}));
    assert_eq!(parameter(&ic,"Comment"),"LM358");assert!(!ic.parameters.iter().any(|p|p.name=="Value"));
    let generic=convert(json!({"name":"CONNECTOR","pre":"J?"}));
    assert_eq!(parameter(&generic,"Comment"),"CONNECTOR");
}

#[test]
fn naming_rules_design_item_comment_and_description() {
    // Capacitor: Comment composes value/voltage/package, Design Item ID is
    // the pure model, description is the parameter string.
    let cap = convert(json!({"name":"CC0603KRX7R9BB105","pre":"C?","package":"C0603","Value":"1uF",
        "Manufacturer":"YAGEO","Manufacturer Part":"CC0603KRX7R9BB105",
        "Capacitance":"1uF","Tolerance":"±10%","Rated Voltage":"50V","Temperature Coefficient":"X7R"}));
    assert_eq!(parameter(&cap, "Comment"), "1uF/50V/C0603");
    assert_eq!(cap.design_item_id.as_deref(), Some("CC0603KRX7R9BB105"));
    assert_eq!(cap.description.as_deref(), Some("容值:1uF;精度:±10%;额定电压:50V;温度系数:X7R;封装:C0603"));
    assert_eq!(parameter(&cap, "LCSC Part"), "C1");

    let resistor = convert(json!({"name":"RC0603FR-07100RL","pre":"R?","package":"R0603","Value":"100Ω",
        "Manufacturer Part":"RC0603FR-07100RL","Tolerance":"±1%"}));
    assert_eq!(parameter(&resistor, "Comment"), "100Ω/1%/R0603");

    let inductor = convert(json!({"name":"NR3015T100M","pre":"L?","package":"L3015","Value":"10uH",
        "Manufacturer Part":"NR3015T100M","Rated Current":"1A"}));
    assert_eq!(parameter(&inductor, "Comment"), "10uH/1A/L3015");

    // Chip: Comment and Design Item ID are the pure model, no C-code suffix;
    // description falls back to brand+model instead of staying empty.
    let chip = convert(json!({"name":"SN6505BQDBVRQ1","pre":"U?","package":"SOT-23-6",
        "Manufacturer":"TI","Manufacturer Part":"SN6505BQDBVRQ1"}));
    assert_eq!(parameter(&chip, "Comment"), "SN6505BQDBVRQ1");
    assert_eq!(chip.design_item_id.as_deref(), Some("SN6505BQDBVRQ1"));
    assert_eq!(chip.description.as_deref(), Some("TI SN6505BQDBVRQ1"));

    // Passive with no voltage anywhere composes value/package (no guessing).
    let bare = convert(json!({"name":"CL10A105KB8NNNC","pre":"C?","package":"C0603","Value":"1uF",
        "Manufacturer Part":"CL10A105KB8NNNC"}));
    assert_eq!(parameter(&bare, "Comment"), "1uF/C0603");
    assert_eq!(bare.design_item_id.as_deref(), Some("CL10A105KB8NNNC"));
}

#[test]
fn comment_middle_segment_from_lcsc_product_name() {
    // C2906982 / C5137636 real c_para: only Value+package, no tolerance or
    // voltage, empty CAD description. The CLI feeds the LCSC product name
    // as the description; Comment must compose all three segments.
    let resistor = convert_with_description(
        json!({"name":"FRC0603F1002TS","pre":"R?","package":"R0603","Value":"10kΩ",
            "Manufacturer":"FOJAN(富捷)","Manufacturer Part":"FRC0603F1002TS"}),
        "厚膜电阻 10kΩ ±1% 100mW");
    assert_eq!(parameter(&resistor, "Comment"), "10KΩ/1%/R0603");

    let cap = convert_with_description(
        json!({"name":"FCC0603B104K500CT","pre":"C?","package":"C0603","Value":"100nF",
            "Manufacturer":"FOJAN(富捷)","Manufacturer Part":"FCC0603B104K500CT"}),
        "100nF ±10% 50V");
    assert_eq!(parameter(&cap, "Comment"), "100nF/50V/C0603");

    // Resistor kilo prefix upper-cased in the Comment value segment only
    // (4.7k -> 4.7K); the Value parameter keeps the source spelling,
    // already-upper-case 100KΩ and a capacitor's 1kV stay untouched.
    assert_eq!(parameter(&resistor, "Value"), "10kΩ");
    let kilo = convert_with_description(
        json!({"name":"RC0603FR-074K70L","pre":"R?","package":"R0603","Value":"4.7k",
            "Manufacturer Part":"RC0603FR-074K70L"}),
        "厚膜电阻 4.7kΩ ±1% 100mW");
    assert_eq!(parameter(&kilo, "Comment"), "4.7K/1%/R0603");
    assert_eq!(parameter(&kilo, "Value"), "4.7k");
    let upper = convert(json!({"name":"0805W8F1003T5E","pre":"R?","package":"R0805","Value":"100KΩ",
        "Manufacturer Part":"0805W8F1003T5E","Tolerance":"±1%"}));
    assert_eq!(parameter(&upper, "Comment"), "100KΩ/1%/R0805");
    let hv_cap = convert_with_description(
        json!({"name":"CC1812KKX7RDBB104","pre":"C?","package":"C1812","Value":"100nF",
            "Manufacturer Part":"CC1812KKX7RDBB104"}),
        "100nF ±10% 1kV X7R 1812");
    assert_eq!(parameter(&hv_cap, "Comment"), "100nF/1kV/C1812");
}

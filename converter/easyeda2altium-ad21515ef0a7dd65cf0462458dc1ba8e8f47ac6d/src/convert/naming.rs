//! Human-facing naming rules (Sato, 2026-12-12): pure model Design Item ID,
//! composed Comment for passives, parameter-string description with a
//! brand+model fallback. Everything here is conservative: a segment is only
//! used when the source data actually carries it (attributes first, then a
//! strict token in the source description); otherwise the caller keeps the
//! original Comment / falls back, never a guessed value.

use crate::easyeda::types::EeSymbolInfo;

fn attribute<'a>(info: &'a EeSymbolInfo, keys: &[&str]) -> Option<&'a str> {
    info.attributes.iter().find_map(|(key, value)| {
        let key = key.trim();
        let key = key.strip_prefix("BOM_").unwrap_or(key);
        keys.iter()
            .any(|wanted| key.eq_ignore_ascii_case(wanted))
            .then(|| value.trim())
            .filter(|value| !value.is_empty())
    })
}

/// First whitespace/comma separated token of `text` that is exactly
/// `<number><unit>` for one of `units` (longest unit wins per token).
fn unit_token(text: &str, units: &[&str]) -> Option<String> {
    for token in text.split(|c: char| c.is_whitespace() || matches!(c, ',' | ';' | '，' | '；')) {
        let token = token.trim_matches(|c| matches!(c, '(' | ')' | '[' | ']' | '（' | '）'));
        for unit in units {
            if let Some(number) = token.strip_suffix(unit) {
                let number = number.trim_start_matches(['±', '+', '-']);
                if !number.is_empty()
                    && number.bytes().all(|b| b.is_ascii_digit() || b == b'.')
                    && number.bytes().any(|b| b.is_ascii_digit())
                {
                    return Some(format!("{number}{unit}"));
                }
            }
        }
    }
    None
}

fn tolerance(info: &EeSymbolInfo) -> Option<String> {
    if let Some(value) = attribute(info, &["Tolerance", "精度", "Tolerance (%)"]) {
        let value = value.trim().trim_start_matches('±').trim();
        if value.ends_with('%') {
            return Some(value.to_string());
        }
        if value.bytes().all(|b| b.is_ascii_digit() || b == b'.') && !value.is_empty() {
            return Some(format!("{value}%"));
        }
        return None;
    }
    unit_token(&info.description, &["%"])
}

fn voltage(info: &EeSymbolInfo) -> Option<String> {
    if let Some(value) = attribute(
        info,
        &["Rated Voltage", "Voltage Rating", "Voltage", "额定电压", "耐压", "Working Voltage"],
    ) {
        if let Some(token) = unit_token(value, &["kV", "KV", "V"]) {
            return Some(token.replace("KV", "kV"));
        }
        return None;
    }
    unit_token(&info.description, &["kV", "V"])
}

fn current(info: &EeSymbolInfo) -> Option<String> {
    if let Some(value) = attribute(
        info,
        &["Rated Current", "Current Rating", "Current", "额定电流", "电流", "Saturation Current"],
    ) {
        if let Some(token) = unit_token(value, &["mA", "A"]) {
            return Some(token);
        }
        return None;
    }
    unit_token(&info.description, &["mA", "A"])
}

/// Middle Comment segment (capacitor voltage / resistor tolerance /
/// inductor current) when the source data actually carries it.
pub fn passive_middle(info: &EeSymbolInfo) -> Option<String> {
    match info.prefix.trim().trim_end_matches('?').to_ascii_uppercase().as_str() {
        "C" => voltage(info),
        "R" => tolerance(info),
        "L" => current(info),
        _ => None,
    }
}

/// Resistor value segment with the kilo prefix upper-cased
/// (`100kΩ` -> `100KΩ`, `4.7k` -> `4.7K`): only a whole value matching
/// `^[0-9.]+kΩ?$` is rewritten, anything else (already `100KΩ`, a
/// capacitor's `1kV` voltage segment, model-like text) is untouched.
/// Applied to the resistor Comment value segment only; the `Value`
/// parameter and descriptions keep the source spelling.
fn resistor_value(value: &str) -> String {
    let (number, suffix) = match value.strip_suffix('Ω') {
        Some(rest) => (rest, "Ω"),
        None => (value, ""),
    };
    match number.strip_suffix('k') {
        Some(digits)
            if !digits.is_empty()
                && digits.bytes().all(|b| b.is_ascii_digit() || b == b'.') =>
        {
            format!("{digits}K{suffix}")
        }
        _ => value.to_string(),
    }
}

/// Composed Comment for passives, e.g. `1uF/50V/C0603`, `100Ω/1%/R0603`,
/// `10uH/1A/L0603`. Source c_para often carries only Value+package (no
/// tolerance/voltage, empty description); the caller then feeds the LCSC
/// product name (e.g. `厚膜电阻 10kΩ ±1% 100mW`, `100nF ±10% 50V`) as the
/// description so the middle segment parses from real product data. When
/// the middle segment is still unknown, compose `value/package` rather
/// than keeping the bare value. `None` only for non-passives or when
/// value/package themselves are unknown.
pub fn passive_comment(info: &EeSymbolInfo) -> Option<String> {
    let prefix = info.prefix.trim().trim_end_matches('?').to_ascii_uppercase();
    if !matches!(prefix.as_str(), "C" | "R" | "L") {
        return None;
    }
    let value = info.value.trim();
    let value = if prefix == "R" {
        resistor_value(value)
    } else {
        value.to_string()
    };
    let package = info.package.trim();
    if value.is_empty() || package.is_empty() || value.contains('/') {
        return None;
    }
    match passive_middle(info) {
        Some(middle) => Some(format!("{value}/{middle}/{package}")),
        None => Some(format!("{value}/{package}")),
    }
}

/// Pure model for Design Item ID / Comment of non-passives: manufacturer
/// part when known, else the source symbol name. No LCSC code suffix; the
/// code lives in the `LCSC Part` parameter.
pub fn model_name(info: &EeSymbolInfo) -> String {
    let mpn = info.mpn.trim();
    if !mpn.is_empty() {
        mpn.to_string()
    } else {
        // Source symbol names often carry a "_<LCSC code>" suffix
        // (e.g. 0805W8F1003T5E_C149504); the pure model drops it.
        let name = info.name.trim();
        let code = info.lcsc_id.trim();
        if !code.is_empty() {
            if let Some(stripped) = name.strip_suffix(code).and_then(|s| s.strip_suffix('_')) {
                if !stripped.is_empty() { return stripped.to_string(); }
            }
        }
        name.to_string()
    }
}

/// Product parameter string from source attributes, e.g.
/// `容值:100nF;精度:±10%;额定电压:1kV;温度系数:X7R`. Only attributes the
/// source actually carries are included; `None` when fewer than two known
/// parameters are present (one lone value is not a parameter string).
pub fn parameter_description(info: &EeSymbolInfo) -> Option<String> {
    const FIELDS: &[(&str, &[&str])] = &[
        ("容值", &["Capacitance", "容值"]),
        ("阻值", &["Resistance", "阻值"]),
        ("感值", &["Inductance", "感值"]),
        ("精度", &["Tolerance", "精度"]),
        ("额定电压", &["Rated Voltage", "Voltage Rating", "额定电压", "耐压"]),
        ("额定电流", &["Rated Current", "Current Rating", "额定电流"]),
        ("温度系数", &["Temperature Coefficient", "温度系数", "Dielectric", "介质"]),
        ("功率", &["Power Rating", "Rated Power", "功率", "额定功率"]),
        ("封装", &["Package", "封装"]),
    ];
    let mut parts = Vec::new();
    for (label, keys) in FIELDS {
        if let Some(value) = attribute(info, keys) {
            parts.push(format!("{label}:{value}"));
        }
    }
    (parts.len() >= 2).then(|| parts.join(";"))
}

/// Symbol description: parameter string first, then the source/product
/// description, then brand+model. Never empty while a model name exists.
pub fn symbol_description(info: &EeSymbolInfo) -> String {
    // The szlcsc parameter string verbatim first, then a
    // parameter string assembled from attributes, then brand+model.
    let source = info.description.trim();
    if !source.is_empty() {
        return source.to_string();
    }
    if let Some(text) = parameter_description(info) {
        return text;
    }
    let manufacturer = info.manufacturer.trim();
    let model = model_name(info);
    if !manufacturer.is_empty() && !model.is_empty() && !model.starts_with(manufacturer) {
        format!("{manufacturer} {model}")
    } else {
        model
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    fn info(prefix: &str, value: &str, package: &str) -> EeSymbolInfo {
        EeSymbolInfo {
            name: "SOURCE".into(),
            prefix: prefix.into(),
            value: value.into(),
            package: package.into(),
            ..Default::default()
        }
    }

    #[test]
    fn passive_comments_compose_from_attributes() {
        let mut cap = info("C?", "1uF", "C0603");
        cap.attributes = vec![("Rated Voltage".into(), "50V".into())];
        assert_eq!(passive_comment(&cap).as_deref(), Some("1uF/50V/C0603"));

        let mut resistor = info("R?", "100Ω", "R0603");
        resistor.attributes = vec![("Tolerance".into(), "±1%".into())];
        assert_eq!(passive_comment(&resistor).as_deref(), Some("100Ω/1%/R0603"));

        let mut inductor = info("L?", "10uH", "L0603");
        inductor.attributes = vec![("额定电流".into(), "1A".into())];
        assert_eq!(passive_comment(&inductor).as_deref(), Some("10uH/1A/L0603"));
    }

    #[test]
    fn passive_comments_fall_back_to_description_tokens() {
        let mut cap = info("C?", "100nF", "C1812");
        cap.description = "100nF ±10% 1kV X7R 1812".into();
        assert_eq!(passive_comment(&cap).as_deref(), Some("100nF/1kV/C1812"));
        let mut resistor = info("R?", "10kΩ", "R0603");
        resistor.description = "10kΩ ±1% 0603".into();
        assert_eq!(passive_comment(&resistor).as_deref(), Some("10KΩ/1%/R0603"));
    }

    #[test]
    fn uncomposable_comments_stay_uncomposed() {
        // No voltage anywhere: do not guess it, but still compose
        // value/package instead of keeping the bare value.
        assert_eq!(passive_comment(&info("C?", "1uF", "C0603")).as_deref(), Some("1uF/C0603"));
        // No package.
        let mut cap = info("C?", "1uF", "");
        cap.attributes = vec![("Voltage".into(), "50V".into())];
        assert_eq!(passive_comment(&cap), None);
        // Chips and other prefixes never compose.
        let mut chip = info("U?", "", "SOT-23-6");
        chip.attributes = vec![("Voltage".into(), "5V".into())];
        assert_eq!(passive_comment(&chip), None);
        // A voltage-looking token must be a whole token, not part of a model.
        let mut cap = info("C?", "1uF", "C0603");
        cap.description = "CL10A105KB8NNNC 0603".into();
        assert_eq!(passive_comment(&cap).as_deref(), Some("1uF/C0603"));
    }

    #[test]
    fn passive_comments_from_lcsc_product_names() {
        // C2906982 FRC0603F1002TS / C5137636 FCC0603B104K500CT: c_para
        // carries only Value+package and an empty description, so the
        // middle segment comes from the LCSC product name fed in as the
        // description by the caller.
        let mut resistor = info("R?", "10kΩ", "R0603");
        resistor.name = "FRC0603F1002TS".into();
        resistor.description = "厚膜电阻 10kΩ ±1% 100mW".into();
        assert_eq!(passive_comment(&resistor).as_deref(), Some("10KΩ/1%/R0603"));

        let mut cap = info("C?", "100nF", "C0603");
        cap.name = "FCC0603B104K500CT".into();
        cap.description = "100nF ±10% 50V".into();
        assert_eq!(passive_comment(&cap).as_deref(), Some("100nF/50V/C0603"));

        // Product name unavailable (offline): two segments, no guessing.
        assert_eq!(passive_comment(&info("R?", "10kΩ", "R0603")).as_deref(), Some("10KΩ/R0603"));
        assert_eq!(passive_comment(&info("C?", "100nF", "C0603")).as_deref(), Some("100nF/C0603"));
    }

    #[test]
    fn model_and_description_fallbacks() {
        let mut chip = info("U?", "", "SOT-23-6");
        chip.mpn = "SN6505BQDBVRQ1".into();
        chip.manufacturer = "TI".into();
        chip.lcsc_id = "C1849490".into();
        assert_eq!(model_name(&chip), "SN6505BQDBVRQ1");
        assert_eq!(symbol_description(&chip), "TI SN6505BQDBVRQ1");

        let mut cap = info("C?", "100nF", "C1812");
        cap.attributes = vec![
            ("容值".into(), "100nF".into()),
            ("精度".into(), "±10%".into()),
            ("额定电压".into(), "1kV".into()),
            ("温度系数".into(), "X7R".into()),
        ];
        assert_eq!(
            symbol_description(&cap),
            "容值:100nF;精度:±10%;额定电压:1kV;温度系数:X7R"
        );

        // Resistor like C149504: source name carries the code suffix,
        // model drops it, Comment composes value/tolerance/package.
        let mut resistor = info("R?", "100kΩ", "R0805");
        resistor.name = "0805W8F1003T5E_C149504".into();
        resistor.lcsc_id = "C149504".into();
        resistor.attributes = vec![("Tolerance".into(), "±1%".into())];
        assert_eq!(model_name(&resistor), "0805W8F1003T5E");
        assert_eq!(passive_comment(&resistor).as_deref(), Some("100KΩ/1%/R0805"));

        // One lone attribute is not a parameter string; source text wins.
        let mut lone = info("C?", "100nF", "C0603");
        lone.attributes = vec![("Capacitance".into(), "100nF".into())];
        lone.description = "陶瓷电容".into();
        assert_eq!(symbol_description(&lone), "陶瓷电容");
    }
    #[test]
    fn resistor_kilo_prefix_uppercased_in_comment_only() {
        // Whole-value `^[0-9.]+kΩ?$` -> K, with or without the Ω.
        assert_eq!(passive_comment(&info("R?", "4.7k", "R0603")).as_deref(), Some("4.7K/R0603"));
        let mut resistor = info("R?", "4.7kΩ", "R0603");
        resistor.attributes = vec![("Tolerance".into(), "±1%".into())];
        assert_eq!(passive_comment(&resistor).as_deref(), Some("4.7KΩ/1%/R0603"));
        // Already upper-case K stays as-is.
        assert_eq!(passive_comment(&info("R?", "100KΩ", "R0805")).as_deref(), Some("100KΩ/R0805"));
        assert_eq!(passive_comment(&info("R?", "100K", "R0805")).as_deref(), Some("100K/R0805"));
        // Capacitor voltage segment `1kV` is not a resistor value: untouched.
        let mut cap = info("C?", "100nF", "C1812");
        cap.description = "100nF ±10% 1kV X7R 1812".into();
        assert_eq!(passive_comment(&cap).as_deref(), Some("100nF/1kV/C1812"));
        // Non-resistor values and non-matching resistor values untouched.
        assert_eq!(passive_comment(&info("L?", "10k", "L0603")).as_deref(), Some("10k/L0603"));
        assert_eq!(passive_comment(&info("R?", "10kV", "R0603")).as_deref(), Some("10kV/R0603"));
    }

    #[test]
    fn sample_table_2026_12_12() {
        // (code, pre, value, package, mpn, manufacturer, product name,
        //  expected comment) — sample-data/samples-2026-12-12.json, real
        // lceda.cn c_para + pro.lceda.cn product names. Description is the
        // product name; model name is the pure mpn.
        let rows = [
            ("C2906982","R?","10kΩ","R0603","FRC0603F1002TS","FOJAN(富捷)","厚膜电阻 10kΩ ±1% 100mW","10KΩ/1%/R0603"),
            ("C5137636","C?","100nF","C0603","FCC0603B104K500CT","FOJAN(富捷)","100nF ±10% 50V","100nF/50V/C0603"),
            ("C489079","C?","100nF","CAP-TH_L13.0-W6.0-P10.00-D0.6","MPX104K31C3KN15600","KNSCHA(科尼盛)","100nF ±10% 275V 305V 310V 等级:X2","100nF/275V/CAP-TH_L13.0-W6.0-P10.00-D0.6"),
            ("C1512027","C?","50nF","C1206","12065C503JAT2A","Kyocera AVX","50nF ±5% 50V","50nF/50V/C1206"),
            ("C21190","R?","1kΩ","R0603","0603WAF1001T5E","UNI-ROYAL(厚声)","厚膜电阻 1kΩ ±1% 100mW","1KΩ/1%/R0603"),
            ("C22775","R?","100Ω","R0603","0603WAF1000T5E","UNI-ROYAL(厚声)","厚膜电阻 100Ω ±1% 100mW","100Ω/1%/R0603"),
            ("C149504","R?","100kΩ","R0805","0805W8F1003T5E","UNI-ROYAL(厚声)","厚膜电阻 100kΩ ±1% 125mW","100KΩ/1%/R0805"),
            ("C48997895","R?","100kΩ","RES-ADJ-SMD_JER33X-1-14","JER33X-1-15","JIERR(捷而瑞)","100KΩ 150mW ±25%","100KΩ/25%/RES-ADJ-SMD_JER33X-1-14"),
        ];
        for (code, pre, value, package, mpn, manufacturer, product, comment) in rows {
            let mut part = info(pre, value, package);
            part.lcsc_id = code.into();
            part.name = mpn.into();
            part.mpn = mpn.into();
            part.manufacturer = manufacturer.into();
            part.description = product.into();
            assert_eq!(passive_comment(&part).as_deref(), Some(comment), "{code}");
            assert_eq!(symbol_description(&part), product, "{code}");
            assert_eq!(model_name(&part), mpn, "{code}");
            // Offline (no product name): two-segment comment, brand+model
            // description, never empty.
            part.description = String::new();
            let offline_value = comment.split('/').next().unwrap();
            assert_eq!(passive_comment(&part).as_deref(), Some(format!("{offline_value}/{package}").as_str()), "{code} offline");
            assert_eq!(symbol_description(&part), format!("{manufacturer} {mpn}"), "{code} offline");
        }
    }

}

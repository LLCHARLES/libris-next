//! Detect and cleanly remove EasyEDA / LCEDA 3D STEP watermark logos while
//! preserving component bodies, pins, Pin-1 dots, polarity bands, and part
//! markings.
//!
//! Two standardized EasyEDA SolidWorks sketch-block templates are handled:
//! 1. The 13-element combined mark (37-face icon + "LCEDA" + "EasyEDA"),
//!    present either as 13 separate thin `MANIFOLD_SOLID_BREP` solids or as
//!    13 separable `FACE_BOUND` protrusions merged onto a planar `ADVANCED_FACE`.
//! 2. The 5-letter "LCEDA" mark (`L, C, E, D, A`) merged as 5 separable
//!    `FACE_BOUND` protrusions/engravings onto a planar `ADVANCED_FACE`.
//!
//! Safety guarantees:
//! - Merged removals require strict topological separability: every edge of
//!   the removed protrusion island must border either another face in the
//!   island or the host face along the removed inner `FACE_BOUND`, guaranteeing
//!   the remaining `CLOSED_SHELL` stays strictly watertight.
//! - Output is verified to contain zero dangling `#id` references and to pass
//!   STEP envelope validation; on any ambiguity or error, the original STEP is
//!   kept unchanged.

use std::collections::{HashMap, HashSet, VecDeque};

use super::model3d::validate_step;

/// Summary of logo removal performed on a STEP file.
#[derive(Debug, Clone, Default, PartialEq, Eq)]
pub struct StripReport {
    pub removed_solids: usize,
    pub removed_merged_13_groups: usize,
    pub removed_merged_5_groups: usize,
    pub removed_faces: usize,
}

impl StripReport {
    pub fn modified(&self) -> bool {
        self.removed_solids > 0
            || self.removed_merged_13_groups > 0
            || self.removed_merged_5_groups > 0
    }
}

/// Remove recognized EasyEDA / LCEDA logos from a normalized STEP buffer.
/// Returns `Some((cleaned_bytes, report))` when at least one logo was safely
/// removed, or `None` if no recognized logo was found or removal could not be
/// verified safe.
pub fn strip_easyeda_logos(step: &[u8]) -> Option<(Vec<u8>, StripReport)> {
    if step.is_empty() || step.len() > 64 * 1024 * 1024 {
        return None;
    }
    let text = std::str::from_utf8(step).ok()?;
    let parsed = parse_step(text)?;

    let mut dead_solids: HashSet<u32> = HashSet::new();
    let mut dead_faces: HashSet<u32> = HashSet::new();
    // host_face_id -> set of FACE_BOUND ids to remove from that face
    let mut host_removed_bounds: HashMap<u32, HashSet<u32>> = HashMap::new();
    let mut report = StripReport::default();

    // 1. Detect separate-solid 13-piece EasyEDA logos.
    detect_separate_13_logos(&parsed, &mut dead_solids, &mut report);

    // 2. Detect merged inner-bound logos (13-piece combined + 5-letter LCEDA).
    detect_merged_logos(
        &parsed,
        &dead_solids,
        &mut dead_faces,
        &mut host_removed_bounds,
        &mut report,
    );

    if !report.modified() {
        return None;
    }

    // Never strip all solids from the model.
    let remaining_solids = parsed
        .solids
        .keys()
        .filter(|id| !dead_solids.contains(id))
        .count();
    if remaining_solids == 0 {
        return None;
    }

    report.removed_faces = dead_faces.len();
    let rewritten = rewrite_step(text, &parsed, &dead_solids, &dead_faces, &host_removed_bounds)?;
    validate_step(&rewritten).ok()?;
    Some((rewritten, report))
}

#[derive(Debug, Clone)]
struct Entity<'a> {
    id: u32,
    start: usize,
    end: usize,
    kind: &'a str,
    args: &'a str,
    refs: Vec<u32>,
}

#[derive(Debug, Clone)]
struct FaceInfo {
    bounds: Vec<u32>,
    surface_id: Option<u32>,
}

#[derive(Debug, Clone)]
struct BoundInfo {
    is_outer: bool,
    edges: Vec<u32>,
}

struct ParsedStep<'a> {
    data_start: usize,
    data_end: usize,
    order: Vec<u32>,
    entities: HashMap<u32, Entity<'a>>,
    points: HashMap<u32, [f64; 3]>,
    plane_normals: HashMap<u32, ([f64; 3], [f64; 3])>,
    vertices: HashMap<u32, u32>,            // VERTEX_POINT -> CARTESIAN_POINT
    edge_verts: HashMap<u32, (u32, u32)>,   // EDGE_CURVE -> (vp1, vp2)
    bounds: HashMap<u32, BoundInfo>,        // FACE_BOUND / FACE_OUTER_BOUND
    faces: HashMap<u32, FaceInfo>,          // ADVANCED_FACE
    edge_to_faces: HashMap<u32, Vec<u32>>,  // EDGE_CURVE -> Vec<ADVANCED_FACE>
    shells: HashMap<u32, Vec<u32>>,         // CLOSED_SHELL -> Vec<ADVANCED_FACE>
    face_to_shell: HashMap<u32, u32>,       // ADVANCED_FACE -> CLOSED_SHELL
    solids: HashMap<u32, u32>,              // MANIFOLD_SOLID_BREP -> CLOSED_SHELL
}

fn parse_step<'a>(text: &'a str) -> Option<ParsedStep<'a>> {
    let bytes = text.as_bytes();
    let mut pos = 0usize;
    let mut in_data = false;
    let mut data_sections = 0usize;
    let mut data_start = 0usize;
    let mut data_end = 0usize;

    let mut order = Vec::new();
    let mut entities = HashMap::new();

    while pos < bytes.len() {
        let rec_start = pos;
        let mut quoted = false;
        let mut found_semi = false;
        while pos < bytes.len() {
            match bytes[pos] {
                b'\'' if quoted && bytes.get(pos + 1) == Some(&b'\'') => pos += 2,
                b'\'' => {
                    quoted = !quoted;
                    pos += 1;
                }
                b'/' if !quoted && bytes.get(pos + 1) == Some(&b'*') => {
                    let close = bytes[pos + 2..].windows(2).position(|w| w == b"*/")?;
                    pos += close + 4;
                }
                b';' if !quoted => {
                    pos += 1;
                    found_semi = true;
                    break;
                }
                _ => pos += 1,
            }
        }
        if !found_semi {
            break;
        }
        let rec_end = pos;
        let raw = &text[rec_start..rec_end - 1];
        let trimmed = trim_step_ws_and_comments(raw);
        if trimmed == "DATA" {
            data_sections += 1;
            if data_sections > 1 {
                return None;
            }
            in_data = true;
            data_start = rec_end;
            continue;
        }
        if trimmed == "ENDSEC" {
            if in_data {
                data_end = rec_start;
                in_data = false;
            }
            continue;
        }
        if !in_data || !trimmed.starts_with('#') {
            continue;
        }
        let (id_part, rhs) = trimmed[1..].split_once('=')?;
        let id = id_part.trim().parse::<u32>().ok()?;
        let rhs = rhs.trim();
        let (kind, args) = if rhs.starts_with('(') {
            ("", rhs)
        } else {
            let (k, rest) = rhs.split_once('(')?;
            (k.trim(), rest.strip_suffix(')')?)
        };
        if matches!(
            kind,
            "MAPPED_ITEM"
                | "REPRESENTATION_MAP"
                | "ITEM_DEFINED_TRANSFORMATION"
                | "CONTEXT_DEPENDENT_SHAPE_REPRESENTATION"
        ) {
            return None;
        }
        let refs = extract_refs(args);
        if entities.contains_key(&id) {
            return None;
        }
        order.push(id);
        entities.insert(
            id,
            Entity {
                id,
                start: rec_start,
                end: rec_end,
                kind,
                args,
                refs,
            },
        );
    }

    if data_sections != 1 || data_end <= data_start {
        return None;
    }

    let mut points = HashMap::new();
    let mut directions = HashMap::new();
    let mut vertices = HashMap::new();
    let mut edge_verts = HashMap::new();
    let mut oriented_edges = HashMap::new();
    let mut shells = HashMap::new();
    let mut face_to_shell = HashMap::new();
    let mut solids = HashMap::new();

    for e in entities.values() {
        match e.kind {
            "CARTESIAN_POINT" => {
                if let Some(p) = parse_vec3(e.args) {
                    points.insert(e.id, p);
                }
            }
            "DIRECTION" => {
                if let Some(d) = parse_vec3(e.args) {
                    if let Some(u) = normalize3(d) {
                        directions.insert(e.id, u);
                    }
                }
            }
            "VERTEX_POINT" => {
                if let Some(&cp) = e.refs.last() {
                    vertices.insert(e.id, cp);
                }
            }
            "EDGE_CURVE" => {
                if e.refs.len() >= 2 {
                    edge_verts.insert(e.id, (e.refs[0], e.refs[1]));
                }
            }
            "ORIENTED_EDGE" => {
                if let Some(&ec) = e.refs.first() {
                    oriented_edges.insert(e.id, ec);
                }
            }
            "CLOSED_SHELL" => {
                for &fid in &e.refs {
                    face_to_shell.insert(fid, e.id);
                }
                shells.insert(e.id, e.refs.clone());
            }
            "MANIFOLD_SOLID_BREP" => {
                if let Some(&sid) = e.refs.first() {
                    solids.insert(e.id, sid);
                }
            }
            _ => {}
        }
    }

    let mut axis_normals = HashMap::new();
    for e in entities.values() {
        if e.kind == "AXIS2_PLACEMENT_3D" && e.refs.len() >= 2 {
            if let (Some(&orig), Some(&zdir)) = (points.get(&e.refs[0]), directions.get(&e.refs[1])) {
                axis_normals.insert(e.id, (orig, zdir));
            }
        }
    }

    let mut plane_normals = HashMap::new();
    for e in entities.values() {
        if e.kind == "PLANE" {
            if let Some(&ax_id) = e.refs.first() {
                if let Some(&ax) = axis_normals.get(&ax_id) {
                    plane_normals.insert(e.id, ax);
                }
            }
        }
    }

    let mut loops = HashMap::new();
    for e in entities.values() {
        if e.kind == "EDGE_LOOP" {
            let mut ecs = Vec::with_capacity(e.refs.len());
            for &oe_id in &e.refs {
                if let Some(&ec_id) = oriented_edges.get(&oe_id) {
                    ecs.push(ec_id);
                }
            }
            loops.insert(e.id, ecs);
        }
    }

    let mut bounds = HashMap::new();
    for e in entities.values() {
        if e.kind == "FACE_BOUND" || e.kind == "FACE_OUTER_BOUND" {
            let is_outer = e.kind == "FACE_OUTER_BOUND";
            let edges = e
                .refs
                .first()
                .and_then(|lid| loops.get(lid))
                .cloned()
                .unwrap_or_default();
            bounds.insert(e.id, BoundInfo { is_outer, edges });
        }
    }

    let mut faces = HashMap::new();
    let mut edge_to_faces: HashMap<u32, Vec<u32>> = HashMap::new();
    for e in entities.values() {
        if e.kind == "ADVANCED_FACE" {
            // ADVANCED_FACE ( 'name', ( #b1, #b2, ... ), #surface, .T. )
            if e.refs.len() >= 2 {
                let surface_id = *e.refs.last().unwrap();
                let b_ids = e.refs[..e.refs.len() - 1].to_vec();
                for &bid in &b_ids {
                    if let Some(b) = bounds.get(&bid) {
                        for &ec in &b.edges {
                            let entry = edge_to_faces.entry(ec).or_default();
                            if !entry.contains(&e.id) {
                                entry.push(e.id);
                            }
                        }
                    }
                }
                faces.insert(
                    e.id,
                    FaceInfo {
                        bounds: b_ids,
                        surface_id: Some(surface_id),
                    },
                );
            }
        }
    }

    Some(ParsedStep {
        data_start,
        data_end,
        order,
        entities,
        points,
        plane_normals,
        vertices,
        edge_verts,
        bounds,
        faces,
        edge_to_faces,
        shells,
        face_to_shell,
        solids,
    })
}

fn trim_step_ws_and_comments(mut s: &str) -> &str {
    loop {
        s = s.trim();
        if let Some(rest) = s.strip_prefix("/*") {
            if let Some(end) = rest.find("*/") {
                s = &rest[end + 2..];
                continue;
            }
        }
        break;
    }
    s
}

fn extract_refs(args: &str) -> Vec<u32> {
    let bytes = args.as_bytes();
    let mut out = Vec::new();
    let mut i = 0;
    let mut quoted = false;
    while i < bytes.len() {
        match bytes[i] {
            b'\'' if quoted && bytes.get(i + 1) == Some(&b'\'') => i += 2,
            b'\'' => {
                quoted = !quoted;
                i += 1;
            }
            b'/' if !quoted && bytes.get(i + 1) == Some(&b'*') => {
                if let Some(end) = bytes[i + 2..].windows(2).position(|w| w == b"*/") {
                    i += end + 4;
                } else {
                    break;
                }
            }
            b'#' if !quoted => {
                i += 1;
                let start = i;
                while i < bytes.len() && bytes[i].is_ascii_digit() {
                    i += 1;
                }
                if i > start {
                    if let Ok(id) = args[start..i].parse::<u32>() {
                        out.push(id);
                    }
                }
            }
            _ => i += 1,
        }
    }
    out
}

fn parse_vec3(args: &str) -> Option<[f64; 3]> {
    let (_, inner) = args.rsplit_once('(')?;
    let (inner, _) = inner.split_once(')')?;
    let mut it = inner.split(',');
    let x = it.next()?.trim().parse::<f64>().ok()?;
    let y = it.next()?.trim().parse::<f64>().ok()?;
    let z = it.next()?.trim().parse::<f64>().ok()?;
    if it.next().is_some() || !x.is_finite() || !y.is_finite() || !z.is_finite() {
        return None;
    }
    Some([x, y, z])
}

fn dot3(a: [f64; 3], b: [f64; 3]) -> f64 {
    a[0] * b[0] + a[1] * b[1] + a[2] * b[2]
}

fn cross3(a: [f64; 3], b: [f64; 3]) -> [f64; 3] {
    [
        a[1] * b[2] - a[2] * b[1],
        a[2] * b[0] - a[0] * b[2],
        a[0] * b[1] - a[1] * b[0],
    ]
}

fn normalize3(v: [f64; 3]) -> Option<[f64; 3]> {
    let len = dot3(v, v).sqrt();
    if !len.is_finite() || len < 1e-12 {
        return None;
    }
    Some([v[0] / len, v[1] / len, v[2] / len])
}

fn plane_basis(normal: [f64; 3]) -> ([f64; 3], [f64; 3], [f64; 3]) {
    let n = normalize3(normal).unwrap_or([0.0, 0.0, 1.0]);
    let ref_axis = if n[0].abs() < 0.8 {
        [1.0, 0.0, 0.0]
    } else {
        [0.0, 1.0, 0.0]
    };
    let u = normalize3(cross3(n, ref_axis)).unwrap_or([1.0, 0.0, 0.0]);
    let v = cross3(n, u);
    (u, v, n)
}

#[derive(Debug, Clone)]
struct LocalBox {
    u_min: f64,
    u_max: f64,
    v_min: f64,
    v_max: f64,
    n_min: f64,
    n_max: f64,
}

impl LocalBox {
    fn from_points(pts: &[[f64; 3]], u: [f64; 3], v: [f64; 3], n: [f64; 3]) -> Option<Self> {
        if pts.is_empty() {
            return None;
        }
        let mut b = LocalBox {
            u_min: f64::INFINITY,
            u_max: f64::NEG_INFINITY,
            v_min: f64::INFINITY,
            v_max: f64::NEG_INFINITY,
            n_min: f64::INFINITY,
            n_max: f64::NEG_INFINITY,
        };
        for &p in pts {
            let pu = dot3(p, u);
            let pv = dot3(p, v);
            let pn = dot3(p, n);
            b.u_min = b.u_min.min(pu);
            b.u_max = b.u_max.max(pu);
            b.v_min = b.v_min.min(pv);
            b.v_max = b.v_max.max(pv);
            b.n_min = b.n_min.min(pn);
            b.n_max = b.n_max.max(pn);
        }
        Some(b)
    }

    fn du(&self) -> f64 {
        self.u_max - self.u_min
    }
    fn dv(&self) -> f64 {
        self.v_max - self.v_min
    }
    fn dn(&self) -> f64 {
        self.n_max - self.n_min
    }
    fn cu(&self) -> f64 {
        0.5 * (self.u_min + self.u_max)
    }
    fn cv(&self) -> f64 {
        0.5 * (self.v_min + self.v_max)
    }
    fn cn(&self) -> f64 {
        0.5 * (self.n_min + self.n_max)
    }
    fn long_2d(&self) -> f64 {
        self.du().max(self.dv())
    }
    fn short_2d(&self) -> f64 {
        self.du().min(self.dv())
    }
    fn aspect_2d(&self) -> f64 {
        let l = self.long_2d();
        if l > 1e-9 { self.short_2d() / l } else { 0.0 }
    }
}

fn collect_faces_points(parsed: &ParsedStep<'_>, face_ids: &[u32]) -> Vec<[f64; 3]> {
    let mut seen_cp = HashSet::new();
    let mut pts = Vec::new();
    for &fid in face_ids {
        let Some(f) = parsed.faces.get(&fid) else { continue };
        for &bid in &f.bounds {
            let Some(b) = parsed.bounds.get(&bid) else { continue };
            for &ec in &b.edges {
                if let Some(&(vp1, vp2)) = parsed.edge_verts.get(&ec) {
                    for vp in [vp1, vp2] {
                        if let Some(&cp) = parsed.vertices.get(&vp) {
                            if seen_cp.insert(cp) {
                                if let Some(&p) = parsed.points.get(&cp) {
                                    pts.push(p);
                                }
                            }
                        }
                    }
                }
            }
        }
    }
    pts
}

/// Infer the extrusion normal of a solid by finding the dominant planar face
/// normal (the plane with the most boundary edges, i.e., the cap of the logo).
fn dominant_solid_normal(parsed: &ParsedStep<'_>, face_ids: &[u32]) -> Option<[f64; 3]> {
    let mut best_edges = 0usize;
    let mut best_normal = None;
    for &fid in face_ids {
        let Some(f) = parsed.faces.get(&fid) else { continue };
        let Some(sid) = f.surface_id else { continue };
        let Some(&(_, normal)) = parsed.plane_normals.get(&sid) else { continue };
        let edge_count: usize = f
            .bounds
            .iter()
            .filter_map(|bid| parsed.bounds.get(bid))
            .map(|b| b.edges.len())
            .sum();
        if edge_count > best_edges {
            best_edges = edge_count;
            best_normal = Some(normal);
        }
    }
    best_normal
}

/// Separate-solid 13-element EasyEDA combined logo detector.
/// Face-count multiset: 37 (icon) + [8, 14, 14, 14, 16, 16, 16, 16, 16, 17, 23, 24].
fn detect_separate_13_logos(
    parsed: &ParsedStep<'_>,
    dead_solids: &mut HashSet<u32>,
    report: &mut StripReport,
) {
    if parsed.solids.len() < 14 {
        return;
    }

    struct SolidCand {
        solid_id: u32,
        face_count: usize,
        pts: Vec<[f64; 3]>,
        normal: Option<[f64; 3]>,
    }

    let mut cands = Vec::with_capacity(parsed.solids.len());
    for (&solid_id, &shell_id) in &parsed.solids {
        let Some(faces) = parsed.shells.get(&shell_id) else { continue };
        let face_count = faces.len();
        if !matches!(face_count, 8 | 14 | 16 | 17 | 23 | 24 | 37) {
            continue;
        }
        let pts = collect_faces_points(parsed, faces);
        if pts.len() < 4 {
            continue;
        }
        let normal = dominant_solid_normal(parsed, faces);
        cands.push(SolidCand {
            solid_id,
            face_count,
            pts,
            normal,
        });
    }

    // Standard 12-letter face-count multiset for separate solids.
    const LETTER_COUNTS: [usize; 12] = [8, 14, 14, 14, 16, 16, 16, 16, 16, 17, 23, 24];

    for icon in cands.iter().filter(|c| c.face_count == 37) {
        if dead_solids.contains(&icon.solid_id) {
            continue;
        }
        let Some(normal) = icon.normal else { continue };
        let (u, v, n) = plane_basis(normal);
        let Some(icon_box) = LocalBox::from_points(&icon.pts, u, v, n) else { continue };
        let h_icon = icon_box.dn();
        let long_icon = icon_box.long_2d();
        let short_icon = icon_box.short_2d();
        // Icon must be a thin extrusion with standard ~0.7335 aspect ratio.
        if h_icon < 1e-4 || h_icon > 0.15 || long_icon < 0.05 || h_icon > long_icon * 0.25 {
            continue;
        }
        let aspect = icon_box.aspect_2d();
        if !(0.68..=0.79).contains(&aspect) {
            continue;
        }

        // Gather coplanar nearby letter candidates.
        let mut nearby: Vec<(usize, u32, f64)> = Vec::new();
        for c in &cands {
            if c.solid_id == icon.solid_id || c.face_count == 37 || dead_solids.contains(&c.solid_id) {
                continue;
            }
            let Some(lb) = LocalBox::from_points(&c.pts, u, v, n) else { continue };
            let dh = (lb.dn() - h_icon).abs();
            let dn_center = (lb.cn() - icon_box.cn()).abs();
            if dh > 0.02 || dn_center > (h_icon * 2.0).max(0.05) {
                continue;
            }
            let dist = (lb.cu() - icon_box.cu()).hypot(lb.cv() - icon_box.cv());
            if dist > long_icon * 4.5 {
                continue;
            }
            let char_span = lb.long_2d();
            if char_span < short_icon * 0.14 || char_span > short_icon * 0.55 {
                continue;
            }
            nearby.push((c.face_count, c.solid_id, dist));
        }

        if let Some(matched) = match_multiset_nearest(&nearby, &LETTER_COUNTS) {
            dead_solids.insert(icon.solid_id);
            for sid in matched {
                dead_solids.insert(sid);
            }
            report.removed_solids += 13;
        }
    }
}

struct Island {
    bound_id: u32,
    faces: Vec<u32>,
    lbox: LocalBox,
    side: i8, // +1 if above host plane, -1 if below
}

/// Merged inner-bound logo detector (handles both 13-element combined mark
/// and 5-letter "LCEDA" mark on planar `ADVANCED_FACE` hosts).
fn detect_merged_logos(
    parsed: &ParsedStep<'_>,
    dead_solids: &HashSet<u32>,
    dead_faces: &mut HashSet<u32>,
    host_removed_bounds: &mut HashMap<u32, HashSet<u32>>,
    report: &mut StripReport,
) {
    let dead_shells: HashSet<u32> = dead_solids
        .iter()
        .filter_map(|sid| parsed.solids.get(sid).copied())
        .collect();

    for (&host_fid, host_face) in &parsed.faces {
        let Some(&host_shell) = parsed.face_to_shell.get(&host_fid) else { continue };
        if dead_shells.contains(&host_shell) || dead_faces.contains(&host_fid) {
            continue;
        }
        let Some(surf_id) = host_face.surface_id else { continue };
        let Some(&(plane_orig, plane_normal)) = parsed.plane_normals.get(&surf_id) else {
            continue;
        };

        let inner_bounds: Vec<u32> = host_face
            .bounds
            .iter()
            .copied()
            .filter(|bid| parsed.bounds.get(bid).is_some_and(|b| !b.is_outer))
            .collect();
        if inner_bounds.len() < 5 {
            continue;
        }

        let (u, v, n) = plane_basis(plane_normal);
        let host_n = dot3(plane_orig, n);

        // Extract strictly separable protrusion/engraving islands.
        let mut islands: Vec<Island> = Vec::new();
        for bid in inner_bounds {
            let Some(comp) = extract_separable_island(parsed, host_fid, host_shell, bid) else {
                continue;
            };
            let pts = collect_faces_points(parsed, &comp);
            let Some(lbox) = LocalBox::from_points(&pts, u, v, n) else { continue };
            let h = lbox.dn();
            if h < 1e-4 || h > 0.15 {
                continue;
            }
            let above = (lbox.n_max - host_n).max(0.0);
            let below = (host_n - lbox.n_min).max(0.0);
            let side = if above >= below { 1 } else { -1 };
            islands.push(Island {
                bound_id: bid,
                faces: comp,
                lbox,
                side,
            });
        }

        if islands.len() < 5 {
            continue;
        }

        // Ensure candidate islands have mutually disjoint face sets before matching.
        let mut used_indices: HashSet<usize> = HashSet::new();

        // --- Template 2A: 13-element combined EasyEDA / LCEDA mark ---
        const MERGED_13_LETTERS: [usize; 12] = [7, 13, 13, 13, 15, 16, 16, 16, 16, 16, 22, 24];
        for (i_idx, icon) in islands.iter().enumerate() {
            if used_indices.contains(&i_idx) || icon.faces.len() != 37 {
                continue;
            }
            let h_icon = icon.lbox.dn();
            let long_icon = icon.lbox.long_2d();
            let short_icon = icon.lbox.short_2d();
            if long_icon < 0.05 || h_icon > long_icon * 0.25 {
                continue;
            }
            if !(0.68..=0.79).contains(&icon.lbox.aspect_2d()) {
                continue;
            }

            let mut nearby: Vec<(usize, u32, f64)> = Vec::new();
            for (j_idx, cand) in islands.iter().enumerate() {
                if j_idx == i_idx || used_indices.contains(&j_idx) || cand.faces.len() == 37 {
                    continue;
                }
                if cand.side != icon.side || (cand.lbox.dn() - h_icon).abs() > 0.02 {
                    continue;
                }
                let dist = (cand.lbox.cu() - icon.lbox.cu()).hypot(cand.lbox.cv() - icon.lbox.cv());
                if dist > long_icon * 4.5 {
                    continue;
                }
                let char_span = cand.lbox.long_2d();
                if char_span < short_icon * 0.14 || char_span > short_icon * 0.55 {
                    continue;
                }
                nearby.push((cand.faces.len(), j_idx as u32, dist));
            }

            if let Some(matched_idx) = match_multiset_nearest(&nearby, &MERGED_13_LETTERS) {
                let mut group_indices = Vec::with_capacity(13);
                group_indices.push(i_idx);
                for idx in matched_idx {
                    group_indices.push(idx as usize);
                }
                if islands_are_disjoint(&islands, &group_indices, dead_faces) {
                    let entry = host_removed_bounds.entry(host_fid).or_default();
                    for idx in group_indices {
                        used_indices.insert(idx);
                        entry.insert(islands[idx].bound_id);
                        for &fid in &islands[idx].faces {
                            dead_faces.insert(fid);
                        }
                    }
                    report.removed_merged_13_groups += 1;
                }
            }
        }

        // --- Template 2B: 5-letter "LCEDA" mark ---
        // Standard face counts: L=7, C=11, D=12, E=13, A=16.
        // Standard width/height ratios relative to capital height H:
        // L: 0.512, C: 0.744 (h ~ 1.024 H), E: 0.537, D: 0.805, A: 0.902.
        for (l_idx, l_isl) in islands.iter().enumerate() {
            if used_indices.contains(&l_idx) || l_isl.faces.len() != 7 {
                continue;
            }
            let h_char = l_isl.lbox.long_2d();
            if h_char < 0.03 || !(0.42..=0.60).contains(&l_isl.lbox.aspect_2d()) {
                continue;
            }
            let thickness = l_isl.lbox.dn();

            // Collect nearby C(11), E(13), D(12), A(16) candidates with matching height & thickness.
            let mut c_cands = Vec::new();
            let mut e_cands = Vec::new();
            let mut d_cands = Vec::new();
            let mut a_cands = Vec::new();

            for (j_idx, cand) in islands.iter().enumerate() {
                if j_idx == l_idx || used_indices.contains(&j_idx) {
                    continue;
                }
                if cand.side != l_isl.side || (cand.lbox.dn() - thickness).abs() > 0.015 {
                    continue;
                }
                let dist = (cand.lbox.cu() - l_isl.lbox.cu()).hypot(cand.lbox.cv() - l_isl.lbox.cv());
                if dist > h_char * 5.0 {
                    continue;
                }
                let ratio_h = cand.lbox.long_2d() / h_char;
                let asp = cand.lbox.aspect_2d();
                match cand.faces.len() {
                    11 if (0.92..=1.12).contains(&ratio_h) && (0.64..=0.84).contains(&asp) => {
                        c_cands.push((j_idx, dist));
                    }
                    13 if (0.90..=1.10).contains(&ratio_h) && (0.45..=0.64).contains(&asp) => {
                        e_cands.push((j_idx, dist));
                    }
                    12 if (0.90..=1.10).contains(&ratio_h) && (0.71..=0.90).contains(&asp) => {
                        d_cands.push((j_idx, dist));
                    }
                    16 if (0.90..=1.10).contains(&ratio_h) && (0.81..=0.99).contains(&asp) => {
                        a_cands.push((j_idx, dist));
                    }
                    _ => {}
                }
            }

            if c_cands.is_empty() || e_cands.is_empty() || d_cands.is_empty() || a_cands.is_empty() {
                continue;
            }
            c_cands.sort_by(|a, b| a.1.total_cmp(&b.1));
            e_cands.sort_by(|a, b| a.1.total_cmp(&b.1));
            d_cands.sort_by(|a, b| a.1.total_cmp(&b.1));
            a_cands.sort_by(|a, b| a.1.total_cmp(&b.1));

            let mut matched_5: Option<[usize; 5]> = None;
            'search: for &(ci, _) in c_cands.iter().take(4) {
                for &(ei, _) in e_cands.iter().take(4) {
                    for &(di, _) in d_cands.iter().take(4) {
                        for &(ai, _) in a_cands.iter().take(4) {
                            let pts = [
                                (islands[l_idx].lbox.cu(), islands[l_idx].lbox.cv()),
                                (islands[ci].lbox.cu(), islands[ci].lbox.cv()),
                                (islands[ei].lbox.cu(), islands[ei].lbox.cv()),
                                (islands[di].lbox.cu(), islands[di].lbox.cv()),
                                (islands[ai].lbox.cu(), islands[ai].lbox.cv()),
                            ];
                            if verify_lceda_line(&pts, h_char) {
                                matched_5 = Some([l_idx, ci, ei, di, ai]);
                                break 'search;
                            }
                        }
                    }
                }
            }

            if let Some(group) = matched_5 {
                if islands_are_disjoint(&islands, &group, dead_faces) {
                    let entry = host_removed_bounds.entry(host_fid).or_default();
                    for idx in group {
                        used_indices.insert(idx);
                        entry.insert(islands[idx].bound_id);
                        for &fid in &islands[idx].faces {
                            dead_faces.insert(fid);
                        }
                    }
                    report.removed_merged_5_groups += 1;
                }
            }
        }
    }
}

/// Verify that 5 letter centers `[L, C, E, D, A]` lie cleanly along one line in
/// monotonic order with standard LCEDA spacing (~3.34 * H total span).
fn verify_lceda_line(pts: &[(f64, f64); 5], h: f64) -> bool {
    let dx = pts[4].0 - pts[0].0;
    let dy = pts[4].1 - pts[0].1;
    let span = dx.hypot(dy);
    if span < h * 2.6 || span > h * 4.4 {
        return false;
    }
    let ux = dx / span;
    let uy = dy / span;
    let mut prev_t = -1.0;
    for &(x, y) in pts {
        let rx = x - pts[0].0;
        let ry = y - pts[0].1;
        let t = rx * ux + ry * uy;
        let perp = (rx * (-uy) + ry * ux).abs();
        if perp > h * 0.20 {
            return false;
        }
        if t <= prev_t + h * 0.35 && prev_t >= 0.0 {
            return false;
        }
        prev_t = t;
    }
    true
}

fn islands_are_disjoint(
    islands: &[Island],
    indices: &[usize],
    already_dead: &HashSet<u32>,
) -> bool {
    let mut seen = HashSet::new();
    for &idx in indices {
        for &fid in &islands[idx].faces {
            if already_dead.contains(&fid) || !seen.insert(fid) {
                return false;
            }
        }
    }
    true
}

fn extract_separable_island(
    parsed: &ParsedStep<'_>,
    host_fid: u32,
    host_shell: u32,
    bound_id: u32,
) -> Option<Vec<u32>> {
    let bound = parsed.bounds.get(&bound_id)?;
    if bound.edges.is_empty() {
        return None;
    }
    let bound_edges: HashSet<u32> = bound.edges.iter().copied().collect();

    let mut visited = HashSet::new();
    visited.insert(host_fid);
    let mut queue = VecDeque::new();
    for &ec in &bound.edges {
        if let Some(adj_faces) = parsed.edge_to_faces.get(&ec) {
            for &adj in adj_faces {
                if visited.insert(adj) {
                    queue.push_back(adj);
                }
            }
        }
    }

    let mut comp = Vec::new();
    let mut comp_set = HashSet::new();
    while let Some(cur) = queue.pop_front() {
        if parsed.face_to_shell.get(&cur) != Some(&host_shell) {
            return None;
        }
        comp.push(cur);
        comp_set.insert(cur);
        if comp.len() > 80 {
            return None;
        }
        let f = parsed.faces.get(&cur)?;
        for &bid in &f.bounds {
            let b = parsed.bounds.get(&bid)?;
            for &ec in &b.edges {
                if let Some(adj_faces) = parsed.edge_to_faces.get(&ec) {
                    for &adj in adj_faces {
                        if visited.insert(adj) {
                            queue.push_back(adj);
                        }
                    }
                }
            }
        }
    }

    if comp.len() < 2 {
        return None;
    }

    // Strict topological separability verification: every edge of every face in
    // `comp` may only touch faces in `comp` or `host_fid` along `bound_edges`.
    for &cf in &comp {
        let f = parsed.faces.get(&cf)?;
        for &bid in &f.bounds {
            let b = parsed.bounds.get(&bid)?;
            for &ec in &b.edges {
                let adj_faces = parsed.edge_to_faces.get(&ec)?;
                for &adj in adj_faces {
                    if !comp_set.contains(&adj) {
                        if adj != host_fid || !bound_edges.contains(&ec) {
                            return None;
                        }
                    }
                }
            }
        }
    }

    Some(comp)
}

/// Match an exact multiset of face counts from `(face_count, item_id, distance)`
/// candidates, preferring closest items when duplicate counts exist.
fn match_multiset_nearest(
    candidates: &[(usize, u32, f64)],
    required: &[usize],
) -> Option<Vec<u32>> {
    let mut by_count: HashMap<usize, Vec<(u32, f64)>> = HashMap::new();
    for &(cnt, id, dist) in candidates {
        by_count.entry(cnt).or_default().push((id, dist));
    }
    for list in by_count.values_mut() {
        list.sort_by(|a, b| a.1.total_cmp(&b.1));
    }

    let mut need: HashMap<usize, usize> = HashMap::new();
    for &c in required {
        *need.entry(c).or_default() += 1;
    }

    let mut chosen = Vec::with_capacity(required.len());
    for (cnt, qty) in need {
        let list = by_count.get(&cnt)?;
        if list.len() < qty {
            return None;
        }
        for &(id, _) in list.iter().take(qty) {
            chosen.push(id);
        }
    }
    Some(chosen)
}

/// Rewrite the STEP DATA section cleanly, removing dead solids, faces, bounds,
/// and any STYLED_ITEM / unreferenced geometry pointing to them, then verify
/// zero dangling references exist.
fn rewrite_step(
    text: &str,
    parsed: &ParsedStep<'_>,
    dead_solids: &HashSet<u32>,
    dead_faces: &HashSet<u32>,
    host_removed_bounds: &HashMap<u32, HashSet<u32>>,
) -> Option<Vec<u8>> {
    // 1. Collect all explicitly removed entity IDs:
    //    - dead_solids + their CLOSED_SHELL + all ADVANCED_FACEs inside them
    //    - dead_faces
    //    - removed FACE_BOUNDs on host faces
    //    - STYLED_ITEMs targeting any dead solid or dead face
    let mut removed: HashSet<u32> = HashSet::new();
    for &sid in dead_solids {
        removed.insert(sid);
        if let Some(&sh_id) = parsed.solids.get(&sid) {
            removed.insert(sh_id);
            if let Some(fids) = parsed.shells.get(&sh_id) {
                for &fid in fids {
                    removed.insert(fid);
                }
            }
        }
    }
    for &fid in dead_faces {
        removed.insert(fid);
    }
    for bounds in host_removed_bounds.values() {
        for &bid in bounds {
            removed.insert(bid);
        }
    }

    // Find STYLED_ITEMs that style any removed entity.
    let mut dead_styled: HashSet<u32> = HashSet::new();
    for e in parsed.entities.values() {
        if e.kind == "STYLED_ITEM" {
            // STYLED_ITEM ( 'name', ( #style_assign ), #target_item )
            if let Some(&target) = e.refs.last() {
                if removed.contains(&target) {
                    dead_styled.insert(e.id);
                    removed.insert(e.id);
                }
            }
        }
    }

    // 2. Build modified record strings for container entities whose reference lists shrink.
    let mut replacements: HashMap<u32, String> = HashMap::new();
    for &id in &parsed.order {
        if removed.contains(&id) {
            continue;
        }
        let e = &parsed.entities[&id];
        let to_strip: Option<&HashSet<u32>> = match e.kind {
            "ADVANCED_BREP_SHAPE_REPRESENTATION" => {
                if e.refs.iter().any(|r| dead_solids.contains(r)) {
                    Some(dead_solids)
                } else {
                    None
                }
            }
            "CLOSED_SHELL" => {
                if e.refs.iter().any(|r| dead_faces.contains(r)) {
                    Some(dead_faces)
                } else {
                    None
                }
            }
            "ADVANCED_FACE" => host_removed_bounds.get(&id),
            "MECHANICAL_DESIGN_GEOMETRIC_PRESENTATION_REPRESENTATION"
            | "PRESENTATION_LAYER_ASSIGNMENT" => {
                if e.refs.iter().any(|r| removed.contains(r)) {
                    Some(&removed)
                } else {
                    None
                }
            }
            _ => None,
        };

        if let Some(strip_set) = to_strip {
            let raw_rec = &text[e.start..e.end];
            let updated = strip_refs_from_first_list(raw_rec, strip_set)?;
            // Safety: a surviving CLOSED_SHELL must still have at least 4 faces,
            // and a surviving ADVANCED_FACE must still have at least 1 bound.
            let new_refs = extract_refs(updated.split_once('(')?.1);
            if e.kind == "CLOSED_SHELL" && new_refs.len() < 4 {
                return None;
            }
            if e.kind == "ADVANCED_FACE" && new_refs.len() < 2 {
                return None;
            }
            replacements.insert(id, updated);
        }
    }

    // 3. Garbage-collect orphaned low-level geometry/topology/style entities
    //    whose in-degree drops to 0 after removing the logo entities.
    let mut ref_count: HashMap<u32, usize> = HashMap::new();
    let mut active_refs: HashMap<u32, Vec<u32>> = HashMap::new();
    for &id in &parsed.order {
        if removed.contains(&id) {
            continue;
        }
        let refs = if let Some(rep) = replacements.get(&id) {
            extract_refs(rep.split_once('(')?.1)
        } else {
            parsed.entities[&id].refs.clone()
        };
        for &r in &refs {
            *ref_count.entry(r).or_default() += 1;
        }
        active_refs.insert(id, refs);
    }

    let mut gc_queue: VecDeque<u32> = VecDeque::new();
    for &id in &parsed.order {
        if removed.contains(&id) {
            continue;
        }
        if is_gc_eligible(parsed.entities[&id].kind) && ref_count.get(&id).copied().unwrap_or(0) == 0 {
            gc_queue.push_back(id);
        }
    }
    while let Some(id) = gc_queue.pop_front() {
        if !removed.insert(id) {
            continue;
        }
        if let Some(refs) = active_refs.remove(&id) {
            for r in refs {
                if let Some(cnt) = ref_count.get_mut(&r) {
                    *cnt = cnt.saturating_sub(1);
                    if *cnt == 0 && !removed.contains(&r) {
                        if let Some(re) = parsed.entities.get(&r) {
                            if is_gc_eligible(re.kind) {
                                gc_queue.push_back(r);
                            }
                        }
                    }
                }
            }
        }
    }

    // 4. Final integrity check: zero dangling references across all surviving entities.
    for refs in active_refs.values() {
        for r in refs {
            if removed.contains(r) {
                return None;
            }
        }
    }

    // 5. Reassemble STEP output preserving header, footer, and untouched records byte-for-byte.
    let mut out = String::with_capacity(text.len());
    out.push_str(&text[..parsed.data_start]);
    for &id in &parsed.order {
        if removed.contains(&id) {
            continue;
        }
        if let Some(rep) = replacements.get(&id) {
            out.push_str(rep);
        } else {
            let e = &parsed.entities[&id];
            out.push_str(&text[e.start..e.end]);
        }
    }
    out.push_str(&text[parsed.data_end..]);
    Some(out.into_bytes())
}

fn is_gc_eligible(kind: &str) -> bool {
    matches!(
        kind,
        "ADVANCED_FACE"
            | "FACE_BOUND"
            | "FACE_OUTER_BOUND"
            | "EDGE_LOOP"
            | "ORIENTED_EDGE"
            | "EDGE_CURVE"
            | "VERTEX_POINT"
            | "CARTESIAN_POINT"
            | "DIRECTION"
            | "VECTOR"
            | "LINE"
            | "CIRCLE"
            | "ELLIPSE"
            | "B_SPLINE_CURVE_WITH_KNOTS"
            | "B_SPLINE_SURFACE_WITH_KNOTS"
            | "PLANE"
            | "CYLINDRICAL_SURFACE"
            | "CONICAL_SURFACE"
            | "SPHERICAL_SURFACE"
            | "TOROIDAL_SURFACE"
            | "AXIS2_PLACEMENT_3D"
            | "PRESENTATION_STYLE_ASSIGNMENT"
            | "SURFACE_STYLE_USAGE"
            | "SURFACE_SIDE_STYLE"
            | "SURFACE_STYLE_FILL_AREA"
            | "FILL_AREA_STYLE"
            | "FILL_AREA_STYLE_COLOUR"
            | "COLOUR_RGB"
    )
}

/// Remove every `#id` in `strip_set` from the first parenthesized `#id` list
/// inside a STEP entity record (e.g. `( #1, #2, #3 )`), preserving formatting
/// outside the list.
fn strip_refs_from_first_list(record: &str, strip_set: &HashSet<u32>) -> Option<String> {
    let open_outer = record.find('(')?;
    let body = &record[open_outer + 1..];
    let bytes = body.as_bytes();
    let mut i = 0;
    let mut quoted = false;
    let mut list_start = None;
    let mut list_end = None;
    while i < bytes.len() {
        match bytes[i] {
            b'\'' if quoted && bytes.get(i + 1) == Some(&b'\'') => i += 2,
            b'\'' => {
                quoted = !quoted;
                i += 1;
            }
            b'(' if !quoted => {
                list_start = Some(i + 1);
                let mut j = i + 1;
                while j < bytes.len() && bytes[j] != b')' {
                    j += 1;
                }
                if j >= bytes.len() {
                    return None;
                }
                list_end = Some(j);
                break;
            }
            _ => i += 1,
        }
    }
    let (ls, le) = (list_start?, list_end?);
    let list_str = &body[ls..le];
    let kept: Vec<&str> = list_str
        .split(',')
        .map(|s| s.trim())
        .filter(|tok| {
            if let Some(num) = tok.strip_prefix('#') {
                if let Ok(id) = num.trim().parse::<u32>() {
                    return !strip_set.contains(&id);
                }
            }
            !tok.is_empty()
        })
        .collect();

    let mut result = String::with_capacity(record.len());
    result.push_str(&record[..open_outer + 1 + ls]);
    if !kept.is_empty() {
        result.push(' ');
        result.push_str(&kept.join(", "));
        result.push(' ');
    }
    result.push_str(&body[le..]);
    Some(result)
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn non_logo_or_invalid_step_is_left_unchanged() {
        assert!(strip_easyeda_logos(b"").is_none());
        assert!(strip_easyeda_logos(b"not a step file").is_none());
        let minimal = b"ISO-10303-21;\nHEADER;ENDSEC;\nDATA;\n#1=MANIFOLD_SOLID_BREP('body',#2);\n#2=CLOSED_SHELL('',(#3,#4,#5,#6));\nENDSEC;\nEND-ISO-10303-21;";
        assert!(strip_easyeda_logos(minimal).is_none());
    }

    #[test]
    fn mapped_item_assembly_is_safely_skipped() {
        let assembly = b"ISO-10303-21;\nHEADER;ENDSEC;\nDATA;\n#1=MAPPED_ITEM('',#2,#3);\nENDSEC;\nEND-ISO-10303-21;";
        assert!(strip_easyeda_logos(assembly).is_none());
    }

    #[test]
    fn strip_refs_from_first_list_preserves_quotes_and_other_ids() {
        let rec = "#10 = ADVANCED_FACE ( 'top(1)', ( #1, #2, #3, #4 ), #99, .T. ) ;";
        let dead: HashSet<u32> = [2, 4].into_iter().collect();
        let out = strip_refs_from_first_list(rec, &dead).unwrap();
        assert_eq!(out, "#10 = ADVANCED_FACE ( 'top(1)', ( #1, #3 ), #99, .T. ) ;");
    }

    #[test]
    fn verify_lceda_line_accepts_collinear_and_rejects_random_positions() {
        let h = 0.8;
        // Real C8734 spacing (~3.34 * H total span, monotonic L-C-E-D-A)
        let valid = [
            (1.318, -0.044),
            (0.747, -0.044),
            (0.079, -0.044),
            (-0.614, -0.044),
            (-1.355, -0.044),
        ];
        assert!(verify_lceda_line(&valid, h));

        // Swapped order (not L-C-E-D-A) must be rejected
        let swapped = [valid[0], valid[2], valid[1], valid[3], valid[4]];
        assert!(!verify_lceda_line(&swapped, h));

        // Scattered non-collinear marks must be rejected
        let scattered = [
            (0.0, 0.0),
            (0.7, 0.5),
            (1.4, -0.4),
            (2.1, 0.3),
            (2.7, 0.0),
        ];
        assert!(!verify_lceda_line(&scattered, h));
    }
}

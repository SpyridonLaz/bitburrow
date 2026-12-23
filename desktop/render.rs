//! Optional offline layout export. No operating-system window or access to the user's catalog.
use super::*;
use epaint::{ImageData, Primitive};
use image::{Rgb, RgbImage};
pub fn run() {
    let ctx = Context::default();
    setup(&ctx);
    let mut app = Desktop {
        profiles: vec![Profile {
            name: "Backup A".into(),
            root: "E:\\".into(),
            sources: vec!["E:\\".into(), r"C:\Users\username\Downloads".into()],
            ..Default::default()
        }],
        filter: "General".into(),
        preview: true,
        ..Default::default()
    };
    if let Some(path) = std::env::args().nth(2) {
        let s = std::fs::read_to_string(path).unwrap();
        app.files = serde_json::from_str(&s).unwrap();
        app.profiles[0].stats(&app.files);
    }
    app.choices = choices(&app.files, &[]);
    app.reset_tree();
    app.tree.expand("", &mut app.fold, true);
    app.refresh_rows();
    app.current = app.rows.first().cloned();
    let mut atlas = ColorImage::filled([1, 1], WHITE);
    for (name, w, h) in [
        ("dashboard", 1210, 830),
        ("collect", 991, 796),
        ("builder", 1210, 830),
        ("settings", 1210, 830),
        ("settings-min", 940, 680),
        ("help-1", 1210, 830),
        ("help-2", 1210, 830),
        ("help-3", 1210, 830),
        ("help-4", 1210, 830),
        ("help-5", 1210, 830),
    ] {
        // Help shots: the modal over the dashboard, tour paused on step N and settled.
        let help = name.strip_prefix("help-").and_then(|n| n.parse::<u8>().ok());
        app.help = help.is_some();
        if let Some(n) = help {
            app.builder = None;
            app.tour.playing = false;
            app.tour.opened = true;
            app.tour.show(n, 0.);
        }
        app.settings = name.starts_with("settings");
        if app.settings {
            app.builder = None;
        }
        app.collect = name != "dashboard" && help.is_none();
        if name == "builder" {
            let mut b = Builder::default();
            b.browse(&app.files, "Default");
            app.builder = Some(b);
        }
        for pass in 0..3 {
            let mut out = ctx.run_ui(
                RawInput {
                    screen_rect: Some(Rect::from_min_size(Pos2::ZERO, vec2(w as f32, h as f32))),
                    time: help.map(|_| 30. + pass as f64),
                    ..Default::default()
                },
                |ui| app.draw(ui),
            );
            for d in out.textures_delta.set.drain().flat_map(|(_, ds)| ds) {
                let ImageData::Color(img) = d.image;
                if let Some([x, y]) = d.pos {
                    for i in 0..img.width() {
                        for j in 0..img.height() {
                            atlas[(x + i, y + j)] = img[(i, j)]
                        }
                    }
                } else {
                    atlas = (*img).clone()
                }
            }
            out.textures_delta.free.clear();
            if pass != 2 {
                continue;
            }
            let mut pic = RgbImage::new(w, h);
            for cmd in ctx.tessellate(out.shapes, out.pixels_per_point) {
                let Primitive::Mesh(m) = cmd.primitive else {
                    continue;
                };
                for tri in m.indices.chunks_exact(3) {
                    let [a, b, c] = [0, 1, 2].map(|i| m.vertices[tri[i] as usize]);
                    let bb = Rect::from_points(&[a.pos, b.pos, c.pos]).intersect(cmd.clip_rect);
                    let cross = |u: Vec2, v: Vec2| u.x * v.y - u.y * v.x;
                    let (u, v) = (b.pos - a.pos, c.pos - a.pos);
                    let det = cross(u, v);
                    if det.abs() < 0.00001 {
                        continue;
                    }
                    for y in bb.min.y as u32..(bb.max.y.ceil() as u32).min(h) {
                        for x in bb.min.x as u32..(bb.max.x.ceil() as u32).min(w) {
                            let p = pos2(x as f32 + 0.5, y as f32 + 0.5) - a.pos;
                            let t = cross(p, v) / det;
                            let s = cross(u, p) / det;
                            let k = 1. - s - t;
                            if t < 0. || s < 0. || k < 0. {
                                continue;
                            }
                            let uv = a.uv + ((b.uv - a.uv) * t + (c.uv - a.uv) * s);
                            let tex = atlas[(
                                (uv.x * atlas.width() as f32) as usize % atlas.width(),
                                (uv.y * atlas.height() as f32) as usize % atlas.height(),
                            )];
                            let col = |i: usize| {
                                (a.color[i] as f32 * k
                                    + b.color[i] as f32 * t
                                    + c.color[i] as f32 * s)
                                    * tex[i] as f32
                                    / 255.
                            };
                            let dst = pic.get_pixel_mut(x, y);
                            *dst = Rgb([0, 1, 2]
                                .map(|i| (col(i) + dst[i] as f32 * (1. - col(3) / 255.)) as u8));
                        }
                    }
                }
            }
            pic.save(format!("target/{name}.png")).unwrap();
        }
    }
}

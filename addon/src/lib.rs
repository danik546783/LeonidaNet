//! LeonidaNet companion native plugin (`LeonidaNet_Addon.dll`) for `menyoo-dx12`.
//!
//! Drop-in companion DLL built on `menyoo-plugin-sdk` v6:
//! - **Auto-apply on world entry:** once the live local ped appears, applies the feature list
//!   from `%LOCALAPPDATA%\LeonidaNet\addon.ini` (or `LEONIDANET_ADDON_CONFIG` override).
//! - **Colored role tag:** HUD badge `[ROLE] NICKNAME` in the top-left, color from the config.
//! - **`/vanish` support:** hides the local ped via the host trainer's live transparency/invisible
//!   feature, discovered dynamically from `list_trainer_capabilities()` (SDK v5) with a
//!   candidate-key fallback.
//! - **F7 creator HUD:** raw `GetAsyncKeyState` polling (no external crates) toggles the badge.
//!
//! Build: `cargo build --release` (see `build.ps1`), copy `target/release/LeonidaNet_Addon.dll`
//! next to the launcher / into `menyooStuff/plugins/`.

// The cdylib is intentionally named `LeonidaNet_Addon.dll` (PascalCase), not snake_case.
#![allow(non_snake_case)]

use std::sync::Mutex;
use std::sync::atomic::{AtomicBool, Ordering};

use menyoo_plugin_sdk::{PluginContext, define_menyoo_plugin};

/// Raw Win32 key-state polling for the F7 hotkey (VK_F7 = 0x76).
const VK_F7: i32 = 0x76;

#[link(name = "user32")]
unsafe extern "system" {
    fn GetAsyncKeyState(v_key: i32) -> i16;
}

/// LeonidaNet weather protocol ids (lowercase name -> id).
///
/// Mirrors the `WEATHER_OK` table used by the menyoo host stubs and the
/// LeonidaNet protocol (`WEATHER <type> <hour> <minute>` broadcast by
/// `resources/leonida-core/server.lua`). Unknown names are ignored safely.
fn weather_id_from_name(name: &str) -> Option<i32> {
    match name.to_ascii_lowercase().as_str() {
        "clear" => Some(1),
        "extrasunny" => Some(2),
        "clouds" => Some(3),
        "overcast" => Some(4),
        "rain" => Some(5),
        "thunder" => Some(6),
        "foggy" => Some(7),
        "snow" => Some(8),
        "storm" => Some(9),
        "night" => Some(10),
        "clearing" => Some(11),
        "xmas" => Some(12),
        "snowlight" => Some(13),
        _ => None,
    }
}

/// Parsed `WEATHER <type> <hour> <minute>` protocol line (server broadcast).
///
/// Returns `None` for malformed lines — callers must never panic on bad input.
fn parse_weather_line(line: &str) -> Option<(String, i32, i32)> {
    let mut parts = line.split_whitespace();
    if parts.next()? != "WEATHER" {
        return None;
    }
    let wtype = parts.next()?.to_ascii_lowercase();
    let hour: i32 = parts.next()?.parse().ok()?;
    let minute: i32 = parts.next()?.parse().ok()?;
    if !(0..=23).contains(&hour) || !(0..=59).contains(&minute) {
        return None;
    }
    Some((wtype, hour, minute))
}

/// Parsed `addon.ini` companion configuration (simple `key=value` lines, `#` comments).
#[derive(Clone, Debug)]
struct AddonConfig {
    nickname: String,
    role: String,
    /// Packed `0xRRGGBBAA` color for the role tag badge.
    rgba: u32,
    autostart: bool,
    features: Vec<String>,
    /// Catalog skin id (1–350, LeonidaNet `assets/skins.json`); 0 — not picked in the launcher.
    skin_id: u32,
    /// Body preset 1–5 (launcher weight presets, synced via the server `/weight` command).
    weight: u8,
    /// Clothing style preset 1–5 (launcher style presets, synced via the server `/style` command).
    style: u8,
    /// Weather type name from the LeonidaNet server (`WEATHER <type> ...` protocol),
    /// e.g. "xmas" / "rain". `None` — keep the host default weather.
    weather: Option<String>,
    /// Server-synced in-game clock (hour 0..23, minute 0..59).
    hour: i32,
    minute: i32,
}

impl Default for AddonConfig {
    fn default() -> Self {
        Self {
            nickname: "PLAYER".to_owned(),
            role: "player".to_owned(),
            rgba: 0x00e5ffaa, // cyan accent, matching the launcher palette
            autostart: true,
            features: Vec::new(),
            skin_id: 0,
            weight: 3,
            style: 3,
            weather: None,
            hour: 12,
            minute: 0,
        }
    }
}

static CONFIG: Mutex<AddonConfig> = Mutex::new(AddonConfig {
    nickname: String::new(),
    role: String::new(),
    rgba: 0x00e5ffaa,
    autostart: true,
    features: Vec::new(),
    skin_id: 0,
    weight: 3,
    style: 3,
    weather: None,
    hour: 12,
    minute: 0,
});
/// Trainer feature key used for vanish; discovered lazily from the capabilities catalog.
static VANISH_KEY: Mutex<Option<String>> = Mutex::new(None);
static VANISH_ON: AtomicBool = AtomicBool::new(false);
static BADGE_ON: AtomicBool = AtomicBool::new(true);
static F7_WAS_DOWN: AtomicBool = AtomicBool::new(false);
static AUTO_APPLIED: AtomicBool = AtomicBool::new(false);
static WEATHER_APPLIED: AtomicBool = AtomicBool::new(false);

fn parse_color(hex: &str) -> Option<u32> {
    let s = hex.trim().trim_start_matches('#');
    if s.len() != 6 {
        return None;
    }
    let rgb = u32::from_str_radix(s, 16).ok()?;
    Some((rgb << 8) | 0xE0) // 0xRRGGBBAA, mostly opaque
}

fn config_path() -> std::path::PathBuf {
    if let Ok(p) = std::env::var("LEONIDANET_ADDON_CONFIG") {
        if !p.is_empty() {
            return std::path::PathBuf::from(p);
        }
    }
    if let Ok(local) = std::env::var("LOCALAPPDATA") {
        let p = std::path::Path::new(&local).join("LeonidaNet").join("addon.ini");
        if p.exists() {
            return p;
        }
    }
    std::path::PathBuf::from("addon.ini")
}

fn load_config(ctx: &PluginContext) -> AddonConfig {
    let path = config_path();
    let mut cfg = AddonConfig::default();
    let Ok(text) = std::fs::read_to_string(&path) else {
        ctx.log_info(&format!(
            "addon.ini not found at {} — using defaults.",
            path.display()
        ));
        return cfg;
    };
    for line in text.lines() {
        let line = line.trim();
        if line.is_empty() || line.starts_with('#') {
            continue;
        }
        let Some((key, value)) = line.split_once('=') else {
            continue;
        };
        let key = key.trim().to_ascii_lowercase();
        let value = value.trim().trim_matches('"').to_owned();
        match key.as_str() {
            "nickname" if !value.is_empty() => cfg.nickname = value,
            "role" if !value.is_empty() => cfg.role = value,
            "color" => {
                if let Some(rgba) = parse_color(&value) {
                    cfg.rgba = rgba;
                }
            }
            "autostart" => cfg.autostart = !matches!(value.as_str(), "0" | "off" | "false" | "no"),
            "features" => {
                cfg.features = value
                    .split(',')
                    .map(|s| s.trim().to_owned())
                    .filter(|s| !s.is_empty())
                    .collect();
            }
            "skin_id" => cfg.skin_id = value.parse().unwrap_or(0),
            "weight" => cfg.weight = value.parse().unwrap_or(3).clamp(1, 5),
            "style" => cfg.style = value.parse().unwrap_or(3).clamp(1, 5),
            "weather" if !value.is_empty() => {
                // Прямой тип («xmas») либо полная протокольная строка
                // «WEATHER xmas 12 30» — обе формы разбираются безопасно.
                if let Some((wtype, hour, minute)) = parse_weather_line(&value) {
                    cfg.weather = Some(wtype);
                    cfg.hour = hour;
                    cfg.minute = minute;
                } else if let Some(id) = weather_id_from_name(&value) {
                    let _ = id; // валидируется при применении
                    cfg.weather = Some(value.to_ascii_lowercase());
                }
            }
            "hour" => cfg.hour = value.parse().unwrap_or(12).clamp(0, 23),
            "minute" => cfg.minute = value.parse().unwrap_or(0).clamp(0, 59),
            _ => {}
        }
    }
    ctx.log_info(&format!(
        "addon.ini loaded: nick={} role={} autostart={} features={} skin_id={} weight={} style={}",
        cfg.nickname,
        cfg.role,
        cfg.autostart,
        cfg.features.join(","),
        cfg.skin_id,
        cfg.weight,
        cfg.style
    ));
    cfg
}

/// Applies the configured trainer features once the live local ped becomes available.
fn apply_config_once(ctx: &PluginContext) {
    if AUTO_APPLIED.load(Ordering::Relaxed) {
        return;
    }
    if ctx.local_ped().is_none() {
        return;
    }
    AUTO_APPLIED.store(true, Ordering::Relaxed);
    let features = CONFIG.lock().unwrap_or_else(|e| e.into_inner()).features.clone();
    if features.is_empty() {
        return;
    }
    let mut applied = Vec::new();
    for key in &features {
        if ctx.set_trainer_feature(key, true) {
            applied.push(key.clone());
        }
    }
    ctx.notify(
        "LeonidaNet Addon",
        "Profile Applied",
        &format!("Auto-applied {} feature(s): {}", applied.len(), applied.join(", ")),
    );
}

/// Applies the server-synced weather/clock once the live world is available.
///
/// Safe by construction: `PluginContext::set_weather`/`set_time` are SDK v2 calls
/// that internally check `has_v2()` and return `false` when the native is
/// unavailable — we simply skip and never panic. Unknown weather names are
/// ignored (no crash), matching the server's forgiving protocol contract.
fn apply_weather_once(ctx: &PluginContext) {
    if WEATHER_APPLIED.load(Ordering::Relaxed) {
        return;
    }
    if ctx.local_ped().is_none() {
        return;
    }
    let (weather, hour, minute) = {
        let cfg = CONFIG.lock().unwrap_or_else(|e| e.into_inner());
        (cfg.weather.clone(), cfg.hour, cfg.minute)
    };
    let Some(name) = weather else {
        WEATHER_APPLIED.store(true, Ordering::Relaxed);
        return;
    };
    WEATHER_APPLIED.store(true, Ordering::Relaxed);
    match weather_id_from_name(&name) {
        Some(id) => {
            let ok_w = ctx.set_weather(id, false);
            let ok_t = ctx.set_time(hour, minute, 0);
            ctx.log_info(&format!(
                "server weather applied: {} (id={}) weather_ok={} time_ok={} clock={:02}:{:02}",
                name, id, ok_w, ok_t, hour, minute
            ));
        }
        None => {
            // Неизвестный тип — безопасно игнорируем (сервер мог прислать
            // weather из новой версии цикла; не роняем аддон).
            ctx.log_warn(&format!("unknown weather '{}' ignored", name));
        }
    }
}

/// Extracts every `"id":"..."` token from the capabilities JSON catalog.
fn extract_ids(json: &str) -> Vec<String> {
    let mut ids = Vec::new();
    let mut rest = json;
    while let Some(pos) = rest.find("\"id\":\"") {
        let after = &rest[pos + 6..];
        match after.find('"') {
            Some(end) => {
                ids.push(after[..end].to_owned());
                rest = &after[end..];
            }
            None => break,
        }
    }
    ids
}

/// Discovers the host trainer feature that hides/makes transparent the local ped.
///
/// Prefers a real match from the live capabilities catalog (SDK v5); falls back to
/// well-known candidate keys. Returns `None` when nothing accepts the toggle.
fn find_vanish_feature(ctx: &PluginContext) -> Option<String> {
    let caps = ctx.list_trainer_capabilities();
    for id in extract_ids(&caps) {
        let lower = id.to_ascii_lowercase();
        if lower.contains("alpha") || lower.contains("invisib") || lower.contains("transparen") {
            return Some(id);
        }
    }
    for candidate in ["vanish", "invisible_ped", "ped_alpha", "player_alpha", "hide_player"] {
        if ctx.get_trainer_feature(candidate).is_ok() {
            return Some(candidate.to_owned());
        }
    }
    None
}

fn toggle_vanish(ctx: PluginContext) {
    let target_on = !VANISH_ON.load(Ordering::Relaxed);
    let mut slot = VANISH_KEY.lock().unwrap_or_else(|e| e.into_inner());
    let key = slot.clone().or_else(|| find_vanish_feature(&ctx));
    match key {
        Some(key) => {
            if ctx.set_trainer_feature(&key, target_on) {
                *slot = Some(key.clone());
                VANISH_ON.store(target_on, Ordering::Relaxed);
                ctx.notify(
                    "LeonidaNet Addon",
                    if target_on { "Vanish ON" } else { "Vanish OFF" },
                    &format!("Ped hide via trainer feature `{key}` -> {target_on}"),
                );
            } else {
                ctx.notify(
                    "LeonidaNet Addon",
                    "Vanish Blocked",
                    "Host refused the toggle (Online Only zero-cheats mode?).",
                );
            }
        }
        None => ctx.notify(
            "LeonidaNet Addon",
            "Vanish Unavailable",
            "No ped transparency feature found on this Menyoo build.",
        ),
    }
}

fn on_init(ctx: PluginContext) -> Result<(), String> {
    ctx.log_info("LeonidaNet Addon initializing (menyoo-plugin-sdk v6)...");
    let cfg = load_config(&ctx);
    *CONFIG.lock().unwrap_or_else(|e| e.into_inner()) = cfg;

    let menu = ctx
        .register_submenu(
            "LeonidaNet Addon",
            "LeonidaNet companion: role tag, vanish, auto profile apply, F7 HUD toggle.",
        )
        .ok_or_else(|| "Host failed to register plugin submenu".to_owned())?;

    menu.on_action(
        "Reload addon.ini",
        "Re-reads %LOCALAPPDATA%\\LeonidaNet\\addon.ini (nickname, role, color, features, skin_id, weight, style).",
        move || {
            let cfg = load_config(&ctx);
            *CONFIG.lock().unwrap_or_else(|e| e.into_inner()) = cfg;
            AUTO_APPLIED.store(false, Ordering::Relaxed);
            WEATHER_APPLIED.store(false, Ordering::Relaxed);
        },
    );

    menu.on_action(
        "Apply Profile Features Now",
        "Applies the configured trainer feature list immediately.",
        move || {
            AUTO_APPLIED.store(false, Ordering::Relaxed);
            WEATHER_APPLIED.store(false, Ordering::Relaxed);
            apply_config_once(&ctx);
            apply_weather_once(&ctx);
        },
    );

    menu.on_action(
        "Toggle Vanish (Hide Ped)",
        "Hides/shows the local ped via the host trainer transparency feature.",
        move || toggle_vanish(ctx),
    );

    menu.on_toggle(
        "Role Tag HUD Badge",
        "Shows/hides the colored [ROLE] NICKNAME badge in the top-left corner.",
        true,
        move |enabled| {
            BADGE_ON.store(enabled, Ordering::Relaxed);
            ctx.notify(
                "LeonidaNet Addon",
                if enabled { "HUD ON" } else { "HUD OFF" },
                "Toggle with F7 at any time.",
            );
        },
    );

    ctx.log_info("LeonidaNet Addon initialized (F7 toggles the role badge).");
    Ok(())
}

fn on_tick(ctx: PluginContext) {
    apply_config_once(&ctx);
    apply_weather_once(&ctx);

    // F7 rising edge -> toggle the role badge.
    let down = (unsafe { GetAsyncKeyState(VK_F7) } as u16) & 0x8000 != 0;
    let was = F7_WAS_DOWN.swap(down, Ordering::Relaxed);
    if down && !was {
        BADGE_ON.fetch_xor(true, Ordering::Relaxed);
    }

    if BADGE_ON.load(Ordering::Relaxed) {
        let cfg = CONFIG.lock().unwrap_or_else(|e| e.into_inner());
        let vanish = VANISH_ON.load(Ordering::Relaxed);
        let tag = format!(
            "[{}] {}{}",
            cfg.role.to_uppercase(),
            cfg.nickname,
            if vanish { " (V)" } else { "" }
        );
        let (w, h) = (18 + tag.len() as i32 * 9, 42);
        ctx.draw_overlay_rect(28, 28, w, h, 0x0e121ee0);
        ctx.draw_overlay_rect(28, 28, 4, h, cfg.rgba);
        ctx.draw_overlay_text(44, 40, &tag, cfg.rgba);
    }
}

fn on_shutdown(_ctx: PluginContext) {
    VANISH_ON.store(false, Ordering::Relaxed);
    BADGE_ON.store(true, Ordering::Relaxed);
    AUTO_APPLIED.store(false, Ordering::Relaxed);
    WEATHER_APPLIED.store(false, Ordering::Relaxed);
}

#[cfg(test)]
mod tests {
    use super::{parse_weather_line, weather_id_from_name};

    #[test]
    fn weather_ids_match_protocol_table() {
        assert_eq!(weather_id_from_name("xmas"), Some(12));
        assert_eq!(weather_id_from_name("SNOWLIGHT"), Some(13));
        assert_eq!(weather_id_from_name("extrasunny"), Some(2));
        assert_eq!(weather_id_from_name("tornado"), None);
        assert_eq!(weather_id_from_name(""), None);
    }

    #[test]
    fn parse_weather_line_accepts_protocol_format() {
        assert_eq!(
            parse_weather_line("WEATHER XMAS 7 5"),
            Some(("xmas".to_owned(), 7, 5))
        );
        // лишние пробелы/регистр — тоже валидно
        assert_eq!(
            parse_weather_line("WEATHER  extrasunny   0 0"),
            Some(("extrasunny".to_owned(), 0, 0))
        );
    }

    #[test]
    fn parse_weather_line_rejects_garbage_safely() {
        assert!(parse_weather_line("").is_none());
        assert!(parse_weather_line("WEATHER").is_none());
        // неизвестный тип разбирается, но отфильтровывается при применении
        assert_eq!(
            parse_weather_line("WEATHER tornado 1 2"),
            Some(("tornado".to_owned(), 1, 2))
        );
        assert!(parse_weather_line("WEATHER xmas 24 0").is_none()); // час вне 0..23
        assert!(parse_weather_line("WEATHER xmas 12 60").is_none()); // минута вне 0..59
        assert!(parse_weather_line("WEATHER xmas noon").is_none());
        assert!(parse_weather_line("CHAT hello world").is_none());
    }
}

define_menyoo_plugin! {
    name: "LeonidaNet Addon",
    version: "3.3.7",
    author: "LeonidaNet",
    description: "LeonidaNet companion: colored role tag HUD, vanish ped hide, auto profile apply, F7 creator HUD toggle.",
    init: on_init,
    tick: Some(on_tick),
    shutdown: Some(on_shutdown),
}
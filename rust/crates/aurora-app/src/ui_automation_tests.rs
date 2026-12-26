//! Headless interaction tests for the desktop egui application.
//!
//! These tests send real pointer and keyboard events through egui's input
//! pipeline. They run without opening a native window or depending on a
//! desktop session.

use super::*;
use egui::{
    epaint::Shape, Event, Key, Modifiers, PointerButton, Pos2, RawInput, Rect, Vec2,
};
use std::{
    fs,
    path::{Path, PathBuf},
    sync::atomic::{AtomicUsize, Ordering},
    time::{SystemTime, UNIX_EPOCH},
};

static NEXT_TEMP_DIRECTORY: AtomicUsize = AtomicUsize::new(0);

struct TestDirectory(PathBuf);

impl TestDirectory {
    fn new() -> Self {
        let nonce = SystemTime::now()
            .duration_since(UNIX_EPOCH)
            .expect("system clock should be after epoch")
            .as_nanos();
        let sequence = NEXT_TEMP_DIRECTORY.fetch_add(1, Ordering::Relaxed);
        let path = std::env::temp_dir().join(format!(
            "aurorix-ui-test-{}-{nonce}-{sequence}",
            std::process::id()
        ));
        fs::create_dir_all(&path).expect("create test directory");
        Self(path)
    }

    fn path(&self) -> &Path {
        &self.0
    }
}

impl Drop for TestDirectory {
    fn drop(&mut self) {
        let _ = fs::remove_dir_all(&self.0);
    }
}

fn run_frame(
    app: &mut AuroraApp,
    context: &egui::Context,
    events: Vec<Event>,
) -> egui::FullOutput {
    let mut input = RawInput::default();
    input.screen_rect = Some(Rect::from_min_size(
        Pos2::ZERO,
        Vec2::new(1400.0, 1000.0),
    ));
    input.events = events;
    context.run(input, |context| app.show_ui(context))
}

fn text_position(output: &egui::FullOutput, label: &str) -> Pos2 {
    output
        .shapes
        .iter()
        .find_map(|clipped| match &clipped.shape {
            Shape::Text(text) if text.galley.job.text == label => {
                Some(text.pos + text.galley.rect.center().to_vec2())
            }
            _ => None,
        })
        .unwrap_or_else(|| panic!("visible UI text not found: {label}"))
}

fn click_text(app: &mut AuroraApp, context: &egui::Context, label: &str) {
    let output = run_frame(app, context, Vec::new());
    let position = text_position(&output, label);
    let modifiers = Modifiers::default();

    run_frame(
        app,
        context,
        vec![
            Event::PointerMoved(position),
            Event::PointerButton {
                pos: position,
                button: PointerButton::Primary,
                pressed: true,
                modifiers,
            },
        ],
    );
    run_frame(
        app,
        context,
        vec![Event::PointerButton {
            pos: position,
            button: PointerButton::Primary,
            pressed: false,
            modifiers,
        }],
    );
    run_frame(app, context, Vec::new());
}

fn replace_text(
    app: &mut AuroraApp,
    context: &egui::Context,
    current: &str,
    replacement: &str,
) {
    let output = run_frame(app, context, Vec::new());
    let position = text_position(&output, current);
    let modifiers = Modifiers::default();

    run_frame(
        app,
        context,
        vec![
            Event::PointerMoved(position),
            Event::PointerButton {
                pos: position,
                button: PointerButton::Primary,
                pressed: true,
                modifiers,
            },
        ],
    );
    run_frame(
        app,
        context,
        vec![Event::PointerButton {
            pos: position,
            button: PointerButton::Primary,
            pressed: false,
            modifiers,
        }],
    );

    let select_all = Modifiers {
        ctrl: true,
        command: true,
        ..Modifiers::default()
    };
    run_frame(
        app,
        context,
        vec![
            Event::Key {
                key: Key::A,
                physical_key: None,
                pressed: true,
                repeat: false,
                modifiers: select_all,
            },
            Event::Key {
                key: Key::A,
                physical_key: None,
                pressed: false,
                repeat: false,
                modifiers: select_all,
            },
            Event::Text(replacement.to_owned()),
        ],
    );
    run_frame(app, context, Vec::new());
}

#[test]
fn app_tabs_switch_using_visible_controls() {
    let mut app = AuroraApp::default();
    let context = egui::Context::default();

    let initial = run_frame(&mut app, &context, Vec::new());
    assert!(text_position(&initial, "Asset editor").x.is_finite());
    assert_eq!(app.active_tab, AppTab::Assets);

    click_text(&mut app, &context, "content.db");
    assert_eq!(app.active_tab, AppTab::Database);
    let database_view = run_frame(&mut app, &context, Vec::new());
    assert!(text_position(&database_view, "Open content.db").x.is_finite());

    click_text(&mut app, &context, "Asset editor");
    assert_eq!(app.active_tab, AppTab::Assets);
}

#[test]
fn game_data_scan_and_title_selection_work_through_the_ui() {
    let temp = TestDirectory::new();
    let game_data = temp.path().join("GameData");
    fs::create_dir_all(game_data.join("4D5307E6_00000001"))
        .expect("create recognized GameData install");

    let mut app = AuroraApp {
        game_data_path: game_data.display().to_string(),
        ..AuroraApp::default()
    };
    let context = egui::Context::default();
    run_frame(&mut app, &context, Vec::new());

    click_text(&mut app, &context, "Scan");

    assert_eq!(app.game_data_entries.len(), 1);
    assert_eq!(app.game_data_status, "1 game(s) found.");

    click_text(&mut app, &context, "Discovered games (1)");
    click_text(&mut app, &context, "Select");

    assert_eq!(
        app.game_data_selected_title_id.as_deref(),
        Some("4D5307E6")
    );
}

fn database_app(path: &Path) -> AuroraApp {
    let database = ContentDatabase::open(path).expect("open test database");
    let table_names = database.table_names().expect("list test database tables");
    let mut app = AuroraApp {
        active_tab: AppTab::Database,
        database: Some(database),
        database_path: Some(path.to_path_buf()),
        table_names,
        selected_table: "ContentItems".into(),
        ..AuroraApp::default()
    };
    app.refresh_database_page();
    app
}

fn create_test_database(path: &Path) {
    let connection = rusqlite::Connection::open(path).expect("create test database");
    connection
        .execute_batch(
            "CREATE TABLE ContentItems (TitleId INTEGER NOT NULL, TitleName TEXT);
             INSERT INTO ContentItems (TitleId, TitleName)
             VALUES (1397030913, 'Before');",
        )
        .expect("create test content table");
}

#[test]
fn database_cell_edit_and_save_create_a_recovery_backup() {
    let temp = TestDirectory::new();
    let path = temp.path().join("content.db");
    create_test_database(&path);

    let mut app = database_app(&path);
    let context = egui::Context::default();
    run_frame(&mut app, &context, Vec::new());

    replace_text(&mut app, &context, "Before", "After");
    assert_eq!(
        app.table_page.as_ref().unwrap().rows[0][1].as_deref(),
        Some("After")
    );

    click_text(&mut app, &context, "Save table cell edits");

    assert!(app.db_status.starts_with("Saved 1 changed row(s)."));
    assert!(!app.table_has_unsaved_edits());
    assert!(fs::read_dir(temp.path())
        .expect("list database directory")
        .flatten()
        .any(|entry| entry.file_name().to_string_lossy().contains(".backup-")));

    let connection = rusqlite::Connection::open(&path).expect("reopen saved database");
    let saved_name: String = connection
        .query_row(
            "SELECT TitleName FROM ContentItems WHERE TitleId = ?1",
            [1397030913_i64],
            |row| row.get(0),
        )
        .expect("read saved title name");
    assert_eq!(saved_name, "After");
}

#[test]
fn database_cell_edit_can_be_discarded_without_writing() {
    let temp = TestDirectory::new();
    let path = temp.path().join("content.db");
    create_test_database(&path);

    let mut app = database_app(&path);
    let context = egui::Context::default();
    run_frame(&mut app, &context, Vec::new());

    replace_text(&mut app, &context, "Before", "Discarded");
    assert!(app.table_has_unsaved_edits());

    click_text(
        &mut app,
        &context,
        "Discard edits and reload from database",
    );

    assert!(app.db_status.starts_with("Unsaved table edits were discarded."));
    assert_eq!(
        app.table_page.as_ref().unwrap().rows[0][1].as_deref(),
        Some("Before")
    );

    let connection = rusqlite::Connection::open(&path).expect("reopen original database");
    let saved_name: String = connection
        .query_row(
            "SELECT TitleName FROM ContentItems WHERE TitleId = ?1",
            [1397030913_i64],
            |row| row.get(0),
        )
        .expect("read unchanged title name");
    assert_eq!(saved_name, "Before");
}

#[test]
fn artwork_slot_selection_updates_the_active_slot_and_preview_generation() {
    let mut app = AuroraApp::default();
    let context = egui::Context::default();
    run_frame(&mut app, &context, Vec::new());

    assert_eq!(app.selected_slot, ArtworkSlot::Cover);
    let generation = app.asset_generation;

    click_text(&mut app, &context, "Cover / Boxart");
    click_text(&mut app, &context, "Background");

    assert_eq!(app.selected_slot, ArtworkSlot::Background);
    assert_eq!(app.asset_generation, generation.wrapping_add(1));
    assert!(app.preview.is_none());
}

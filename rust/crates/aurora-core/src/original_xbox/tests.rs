use super::*;
use std::{
    fs::{self, File},
    io::{Read, Write},
    net::TcpListener,
    sync::{
        atomic::{AtomicU64, AtomicUsize, Ordering},
        Mutex,
    },
    thread,
    time::{Duration, Instant, SystemTime},
};
use zip::{write::SimpleFileOptions, ZipArchive, ZipWriter};

const MOBCAT: &[u8] = include_bytes!("../../tests/fixtures/original_xbox/mobcat_valid.db");
const MOBCAT_CHANGED: &[u8] =
    include_bytes!("../../tests/fixtures/original_xbox/mobcat_changed_schema.db");
const WORKBOOK: &[u8] = include_bytes!("../../tests/fixtures/original_xbox/synopsis_valid.xlsx");
const WORKBOOK_CHANGED: &[u8] =
    include_bytes!("../../tests/fixtures/original_xbox/synopsis_changed_schema.xlsx");
const WORKBOOK_CORRUPT: &[u8] =
    include_bytes!("../../tests/fixtures/original_xbox/synopsis_corrupt.xlsx");
const WORKBOOK_OVERSIZED: &[u8] =
    include_bytes!("../../tests/fixtures/original_xbox/synopsis_oversized.xlsx");
const HTML: &[u8] = b"<html>upstream error</html>";

#[derive(Clone)]
enum Reply {
    Ok(Vec<u8>),
    Status(&'static str, &'static str),
    /// Declares more bytes than it sends.
    Truncated(Vec<u8>),
    /// No Content-Length; the body ends when the connection closes.
    Unsized(Vec<u8>),
    /// Sends one byte at a time, never finishing within the attempt timeout.
    Drip,
}

/// Serves scripted replies by path. The last reply for a path repeats.
struct Server {
    base: String,
    requests: Arc<Mutex<Vec<String>>>,
}

impl Server {
    fn start(routes: Vec<(&'static str, Vec<Reply>)>) -> Self {
        let listener = TcpListener::bind("127.0.0.1:0").unwrap();
        let base = format!("http://{}", listener.local_addr().unwrap());
        let requests = Arc::new(Mutex::new(Vec::new()));
        let seen = Arc::clone(&requests);
        thread::spawn(move || {
            for stream in listener.incoming() {
                let Ok(mut stream) = stream else { break };
                let mut request = [0_u8; 4096];
                let read = stream.read(&mut request).unwrap_or(0);
                let line = String::from_utf8_lossy(&request[..read]).into_owned();
                let path = line.split_whitespace().nth(1).unwrap_or("/").to_owned();
                let number = {
                    let mut seen = seen.lock().unwrap();
                    seen.push(path.clone());
                    seen.iter().filter(|other| **other == path).count() - 1
                };
                let reply = routes
                    .iter()
                    .find(|(route, _)| *route == path)
                    .and_then(|(_, replies)| replies.get(number).or(replies.last()))
                    .cloned()
                    .unwrap_or(Reply::Status("404 Not Found", ""));
                respond(&mut stream, reply);
            }
        });
        Self { base, requests }
    }

    fn count(&self, path: &str) -> usize {
        self.requests
            .lock()
            .unwrap()
            .iter()
            .filter(|seen| *seen == path)
            .count()
    }

    fn total(&self) -> usize {
        self.requests.lock().unwrap().len()
    }
}

fn respond(stream: &mut std::net::TcpStream, reply: Reply) {
    let head = |status: &str, extra: &str, length: Option<usize>| {
        let length = length.map_or_else(String::new, |n| format!("Content-Length: {n}\r\n"));
        format!("HTTP/1.1 {status}\r\n{extra}{length}Connection: close\r\n\r\n")
    };
    match reply {
        Reply::Ok(body) => {
            let _ = stream.write_all(head("200 OK", "", Some(body.len())).as_bytes());
            let _ = stream.write_all(&body);
        }
        Reply::Status(status, headers) => {
            let _ = stream.write_all(head(status, headers, Some(0)).as_bytes());
        }
        Reply::Truncated(body) => {
            let _ = stream.write_all(head("200 OK", "", Some(body.len() + 100)).as_bytes());
            let _ = stream.write_all(&body);
        }
        Reply::Unsized(body) => {
            let _ = stream.write_all(head("200 OK", "", None).as_bytes());
            let _ = stream.write_all(&body);
        }
        Reply::Drip => {
            let _ = stream.write_all(head("200 OK", "", None).as_bytes());
            for _ in 0..200 {
                if stream.write_all(b"x").is_err() {
                    break;
                }
                thread::sleep(Duration::from_millis(25));
            }
        }
    }
}

struct Directory(PathBuf);

impl Directory {
    fn new() -> Self {
        static SEQUENCE: AtomicU64 = AtomicU64::new(0);
        let path = std::env::temp_dir().join(format!(
            "aurorix-og-xbox-{}-{}",
            std::process::id(),
            SEQUENCE.fetch_add(1, Ordering::Relaxed)
        ));
        let _ = fs::remove_dir_all(&path);
        fs::create_dir_all(&path).unwrap();
        Self(path)
    }

    fn seed(&self, name: &str, bytes: &[u8]) -> PathBuf {
        let path = self.0.join(name);
        fs::write(&path, bytes).unwrap();
        path
    }

    fn names(&self) -> Vec<String> {
        let mut names: Vec<String> = fs::read_dir(&self.0)
            .unwrap()
            .map(|entry| entry.unwrap().file_name().to_string_lossy().into_owned())
            .collect();
        names.sort();
        names
    }
}

impl Drop for Directory {
    fn drop(&mut self) {
        let _ = fs::remove_dir_all(&self.0);
    }
}

fn expire(path: &Path) {
    let old = SystemTime::now() - Duration::from_secs(8 * 24 * 60 * 60);
    File::options()
        .write(true)
        .open(path)
        .unwrap()
        .set_modified(old)
        .unwrap();
}

fn policy() -> CachePolicy {
    CachePolicy {
        attempt_timeout: Duration::from_secs(5),
        retry_unit: Duration::ZERO,
        ..CachePolicy::default()
    }
}

fn client_with(server: &Server, directory: &Directory, policy: CachePolicy) -> OriginalXboxClient {
    OriginalXboxClient::with_sources(
        directory.0.clone(),
        format!("{}/db", server.base),
        format!("{}/xlsx", server.base),
        policy,
    )
    .unwrap()
}

fn client(server: &Server, directory: &Directory) -> OriginalXboxClient {
    client_with(server, directory, policy())
}

fn lookup(
    client: &OriginalXboxClient,
    id: &str,
) -> std::result::Result<Option<OriginalXboxGameInfo>, OriginalXboxError> {
    client.get_game_info(id, &AtomicBool::new(false))
}

fn serving(db: Vec<Reply>, xlsx: Vec<Reply>) -> Server {
    Server::start(vec![("/db", db), ("/xlsx", xlsx)])
}

fn healthy() -> Server {
    serving(
        vec![Reply::Ok(MOBCAT.to_vec())],
        vec![Reply::Ok(WORKBOOK.to_vec())],
    )
}

/// Replaces, removes or adds parts of the valid workbook.
fn rewrite_workbook(changes: &[(&str, Option<&str>)]) -> Vec<u8> {
    let mut source = ZipArchive::new(std::io::Cursor::new(WORKBOOK)).unwrap();
    let mut writer = ZipWriter::new(std::io::Cursor::new(Vec::new()));
    let names: Vec<String> = source
        .file_names()
        .map(|name| name.unwrap().into_owned())
        .collect();
    for name in &names {
        if changes.iter().any(|(changed, _)| changed == name) {
            continue;
        }
        let mut text = Vec::new();
        source
            .by_name(name)
            .unwrap()
            .read_to_end(&mut text)
            .unwrap();
        writer
            .start_file(name.as_str(), SimpleFileOptions::default())
            .unwrap();
        writer.write_all(&text).unwrap();
    }
    for (name, text) in changes {
        if let Some(text) = text {
            writer
                .start_file(*name, SimpleFileOptions::default())
                .unwrap();
            writer.write_all(text.as_bytes()).unwrap();
        }
    }
    writer.finish().unwrap().into_inner()
}

#[test]
fn downloads_both_sources_and_merges_the_exact_title_match() {
    let server = healthy();
    let directory = Directory::new();

    let info = lookup(&client(&server, &directory), " 0x54530001 ")
        .unwrap()
        .unwrap();

    assert_eq!(
        info,
        OriginalXboxGameInfo {
            title_id: "54530001".into(),
            title_name: Some("Fixture Quest".into()),
            description: Some("An invented synopsis for tests.".into()),
            publisher: Some("Fixture Publishing".into()),
            developer: Some("Fixture Studio".into()),
            release_date: Some("02 Mar 2003".into()),
            genre: Some("Action".into()),
        }
    );
    assert_eq!(
        directory.names(),
        [
            MOBCAT_FILE.to_owned(),
            format!("{MOBCAT_FILE}.sha256"),
            SYNOPSIS_FILE.to_owned(),
            format!("{SYNOPSIS_FILE}.sha256"),
        ]
    );
}

#[test]
fn publisher_falls_back_to_mobcat_and_unmatched_titles_keep_only_mobcat_fields() {
    let server = healthy();
    let directory = Directory::new();
    let client = client(&server, &directory);

    let racer = lookup(&client, "54530002").unwrap().unwrap();
    assert_eq!(racer.publisher.as_deref(), Some("Racer Publisher"));
    assert_eq!(racer.developer.as_deref(), Some("Sample Works"));

    let unlisted = lookup(&client, "54530003").unwrap().unwrap();
    assert_eq!(unlisted.title_name.as_deref(), Some("Unlisted Game"));
    assert_eq!(unlisted.publisher.as_deref(), Some("Lone Publisher"));
    assert_eq!(unlisted.description, None);
    assert_eq!(server.total(), 2, "fresh caches are reused");
}

#[test]
fn unknown_title_id_does_not_request_the_workbook() {
    let server = healthy();
    let directory = Directory::new();

    assert_eq!(
        lookup(&client(&server, &directory), "FFFFFFFF").unwrap(),
        None
    );
    assert_eq!(server.count("/xlsx"), 0);
}

#[test]
fn invalid_title_id_is_rejected_before_any_request() {
    let server = healthy();
    let directory = Directory::new();

    assert!(matches!(
        lookup(&client(&server, &directory), "5453000G"),
        Err(OriginalXboxError::InvalidTitleId)
    ));
    assert_eq!(server.total(), 0);
}

#[test]
fn fresh_cache_needs_no_provider() {
    let server = serving(vec![], vec![]);
    let directory = Directory::new();
    directory.seed(MOBCAT_FILE, MOBCAT);
    directory.seed(SYNOPSIS_FILE, WORKBOOK);

    assert!(lookup(&client(&server, &directory), "54530001")
        .unwrap()
        .is_some());
    assert_eq!(server.total(), 0);
}

#[test]
fn expired_cache_is_refreshed() {
    let server = healthy();
    let directory = Directory::new();
    expire(&directory.seed(MOBCAT_FILE, MOBCAT));
    expire(&directory.seed(SYNOPSIS_FILE, WORKBOOK));

    lookup(&client(&server, &directory), "54530001").unwrap();

    assert_eq!((server.count("/db"), server.count("/xlsx")), (1, 1));
}

#[test]
fn expired_cache_survives_every_kind_of_failed_refresh() {
    for failure in [
        Reply::Status("503 Service Unavailable", ""),
        Reply::Status("404 Not Found", ""),
        Reply::Ok(HTML.to_vec()),
        Reply::Truncated(WORKBOOK.to_vec()),
        Reply::Ok(WORKBOOK_CHANGED.to_vec()),
        Reply::Ok(WORKBOOK_CORRUPT.to_vec()),
        Reply::Ok(WORKBOOK_OVERSIZED.to_vec()),
    ] {
        let server = serving(vec![], vec![failure]);
        let directory = Directory::new();
        directory.seed(MOBCAT_FILE, MOBCAT);
        let workbook = directory.seed(SYNOPSIS_FILE, WORKBOOK);
        expire(&workbook);

        let info = lookup(&client(&server, &directory), "54530001")
            .unwrap()
            .unwrap();

        assert_eq!(info.developer.as_deref(), Some("Fixture Studio"));
        assert_eq!(fs::read(&workbook).unwrap(), WORKBOOK);
        assert_eq!(directory.names(), [MOBCAT_FILE, SYNOPSIS_FILE]);
    }
}

#[test]
fn expired_database_survives_a_changed_schema_download() {
    let server = serving(vec![Reply::Ok(MOBCAT_CHANGED.to_vec())], vec![]);
    let directory = Directory::new();
    let database = directory.seed(MOBCAT_FILE, MOBCAT);
    expire(&database);
    directory.seed(SYNOPSIS_FILE, WORKBOOK);

    assert!(lookup(&client(&server, &directory), "54530001")
        .unwrap()
        .is_some());
    assert_eq!(fs::read(&database).unwrap(), MOBCAT);
}

#[test]
fn offline_without_a_cache_is_an_error_naming_provider_and_file() {
    let server = serving(vec![Reply::Status("503 Service Unavailable", "")], vec![]);
    let directory = Directory::new();

    let error = lookup(&client(&server, &directory), "54530001").unwrap_err();

    assert!(matches!(error, OriginalXboxError::Download { .. }));
    let message = error.to_string();
    assert!(message.contains("127.0.0.1") && message.contains(MOBCAT_FILE));
    assert_eq!(server.count("/db"), 2);
    assert!(directory.names().is_empty());
}

#[test]
fn transient_statuses_are_retried_once() {
    for status in [
        "408 Request Timeout",
        "425 Too Early",
        "429 Too Many Requests",
        "500 Internal Server Error",
    ] {
        let server = serving(
            vec![Reply::Status(status, ""), Reply::Ok(MOBCAT.to_vec())],
            vec![Reply::Ok(WORKBOOK.to_vec())],
        );
        let directory = Directory::new();

        assert!(lookup(&client(&server, &directory), "54530001").is_ok());
        assert_eq!(server.count("/db"), 2, "{status}");
    }
}

#[test]
fn permanent_client_errors_are_not_retried() {
    let server = serving(vec![Reply::Status("403 Forbidden", "")], vec![]);
    let directory = Directory::new();

    assert!(lookup(&client(&server, &directory), "54530001").is_err());
    assert_eq!(server.count("/db"), 1);
}

#[test]
fn retry_after_overrides_the_default_delay() {
    let server = serving(
        vec![
            Reply::Status("503 Service Unavailable", "Retry-After: 0\r\n"),
            Reply::Ok(MOBCAT.to_vec()),
        ],
        vec![Reply::Ok(WORKBOOK.to_vec())],
    );
    let directory = Directory::new();
    let slow_retry = CachePolicy {
        retry_unit: Duration::from_secs(20),
        ..policy()
    };
    let started = Instant::now();

    lookup(&client_with(&server, &directory, slow_retry), "54530001").unwrap();

    assert!(started.elapsed() < Duration::from_secs(10));
}

#[test]
fn invalid_content_is_retried_then_reported_with_diagnostics() {
    let server = serving(vec![Reply::Ok(HTML.to_vec())], vec![]);
    let directory = Directory::new();

    let error = lookup(&client(&server, &directory), "54530001").unwrap_err();

    assert!(matches!(error, OriginalXboxError::InvalidDownload { .. }));
    let message = error.to_string();
    for expected in [
        "not a SQLite database",
        "HTTP 200 OK",
        "/db",
        "File signature",
    ] {
        assert!(message.contains(expected), "{message}");
    }
    assert_eq!(server.count("/db"), 2);
    assert!(directory.names().is_empty());
}

#[test]
fn changed_schemas_are_rejected_with_the_missing_column() {
    let server = serving(vec![Reply::Ok(MOBCAT_CHANGED.to_vec())], vec![]);
    let error = lookup(&client(&server, &Directory::new()), "54530001").unwrap_err();
    assert!(error.to_string().contains("unexpected columns"), "{error}");

    let server = serving(
        vec![Reply::Ok(MOBCAT.to_vec())],
        vec![Reply::Ok(WORKBOOK_CHANGED.to_vec())],
    );
    let error = lookup(&client(&server, &Directory::new()), "54530001").unwrap_err();
    assert!(
        error
            .to_string()
            .contains("required column(s): overview/synopsis"),
        "{error}"
    );
}

#[test]
fn corrupt_and_oversized_workbooks_are_rejected() {
    for (workbook, expected) in [
        (WORKBOOK_CORRUPT, "not an Excel workbook"),
        (WORKBOOK_OVERSIZED, "exceeds the allowed size"),
    ] {
        let server = serving(
            vec![Reply::Ok(MOBCAT.to_vec())],
            vec![Reply::Ok(workbook.to_vec())],
        );
        let directory = Directory::new();

        let error = lookup(&client(&server, &directory), "54530001").unwrap_err();

        assert!(error.to_string().contains(expected), "{error}");
        assert!(!directory.0.join(SYNOPSIS_FILE).exists());
    }
}

#[test]
fn structurally_unsafe_workbooks_are_rejected() {
    let relationships = |attributes: &str| {
        format!(
            "<Relationships xmlns=\"http://schemas.openxmlformats.org/package/2006/relationships\">\
             <Relationship Id=\"rId1\" Type=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships/worksheet\" {attributes}/>\
             <Relationship Id=\"rId2\" Type=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships/worksheet\" Target=\"worksheets/sheet2.xml\"/>\
             </Relationships>"
        )
    };
    let external = relationships("Target=\"worksheets/sheet1.xml\" TargetMode=\"External\"");
    let remote = relationships("Target=\"https://example.com/xl/worksheets/sheet1.xml\"");
    let missing = relationships("Target=\"worksheets/sheet9.xml\"");
    let dtd = "<!DOCTYPE Types [<!ENTITY a \"a\">]><Types/>";
    let cases: [&[(&str, Option<&str>)]; 7] = [
        &[("xl/_rels/workbook.xml.rels", Some(&external))],
        &[("xl/_rels/workbook.xml.rels", Some(&remote))],
        &[("xl/_rels/workbook.xml.rels", Some(&missing))],
        &[("xl/workbook.xml", None)],
        &[("[Content_Types].xml", Some(dtd))],
        &[("xl/worksheets/sheet2.xml", Some("<worksheet/>"))],
        &[("xl/sharedStrings.xml", Some("<nope/>"))],
    ];

    assert!(workbook::parse(&rewrite_workbook(&[])).is_ok());
    for changes in cases {
        assert!(
            workbook::parse(&rewrite_workbook(changes)).is_err(),
            "{}",
            changes[0].0
        );
    }
}

#[test]
fn too_many_zip_entries_are_rejected() {
    let names: Vec<String> = (0..1025).map(|number| format!("extra/{number}")).collect();
    let changes: Vec<(&str, Option<&str>)> = names
        .iter()
        .map(|name| (name.as_str(), Some("x")))
        .collect();

    let error = workbook::parse(&rewrite_workbook(&changes)).unwrap_err();

    assert!(error.contains("too many ZIP entries"));
}

#[test]
fn oversized_downloads_are_not_retried_or_kept() {
    let small = CachePolicy {
        max_bytes: MOBCAT.len() as u64 - 1,
        ..policy()
    };
    for reply in [Reply::Ok(MOBCAT.to_vec()), Reply::Unsized(MOBCAT.to_vec())] {
        let server = serving(vec![reply], vec![]);
        let directory = Directory::new();

        let error =
            lookup(&client_with(&server, &directory, small.clone()), "54530001").unwrap_err();

        assert!(
            matches!(error, OriginalXboxError::TooLarge { .. }),
            "{error}"
        );
        assert_eq!(server.count("/db"), 1);
        assert!(directory.names().is_empty());
    }
}

#[test]
fn truncated_download_is_retried_and_never_cached() {
    let server = serving(vec![Reply::Truncated(MOBCAT.to_vec())], vec![]);
    let directory = Directory::new();

    assert!(lookup(&client(&server, &directory), "54530001").is_err());
    assert_eq!(server.count("/db"), 2);
    assert!(directory.names().is_empty());
}

#[test]
fn a_dripping_body_is_stopped_by_the_attempt_timeout() {
    let server = serving(vec![Reply::Drip], vec![]);
    let directory = Directory::new();
    let impatient = CachePolicy {
        attempt_timeout: Duration::from_millis(200),
        ..policy()
    };

    let error = lookup(&client_with(&server, &directory, impatient), "54530001").unwrap_err();

    assert!(
        matches!(error, OriginalXboxError::Timeout { .. }),
        "{error}"
    );
    assert!(directory.names().is_empty());
}

#[test]
fn cancellation_is_not_hidden_by_an_expired_cache() {
    let server = serving(vec![Reply::Status("503 Service Unavailable", "")], vec![]);
    let directory = Directory::new();
    expire(&directory.seed(MOBCAT_FILE, MOBCAT));
    let waiting = CachePolicy {
        retry_unit: Duration::from_secs(20),
        ..policy()
    };
    let client = client_with(&server, &directory, waiting);
    let cancelled = Arc::new(AtomicBool::new(false));
    let flag = Arc::clone(&cancelled);
    let canceller = thread::spawn(move || {
        thread::sleep(Duration::from_millis(300));
        flag.store(true, Ordering::Release);
    });
    let started = Instant::now();

    let result = client.get_game_info("54530001", &cancelled);

    canceller.join().unwrap();
    assert!(matches!(result, Err(OriginalXboxError::Cancelled)));
    assert!(started.elapsed() < Duration::from_secs(10));
}

#[test]
fn cancellation_before_start_makes_no_request() {
    let server = healthy();
    let directory = Directory::new();

    let result = client(&server, &directory).get_game_info("54530001", &AtomicBool::new(true));

    assert!(matches!(result, Err(OriginalXboxError::Cancelled)));
    assert_eq!(server.total(), 0);
}

#[test]
fn an_invalid_fresh_cache_is_replaced() {
    let server = healthy();
    let directory = Directory::new();
    directory.seed(MOBCAT_FILE, HTML);
    directory.seed(SYNOPSIS_FILE, WORKBOOK_CORRUPT);

    assert!(lookup(&client(&server, &directory), "54530001")
        .unwrap()
        .is_some());
    assert_eq!((server.count("/db"), server.count("/xlsx")), (1, 1));
}

#[test]
fn a_cache_changed_after_download_is_fetched_again() {
    let server = healthy();
    let directory = Directory::new();
    let client = client(&server, &directory);
    lookup(&client, "54530001").unwrap();
    // Still a valid workbook, but not the bytes that were downloaded.
    directory.seed(SYNOPSIS_FILE, &rewrite_workbook(&[]));

    lookup(&client, "54530001").unwrap();

    assert_eq!(server.count("/xlsx"), 2);
}

#[test]
fn a_replaced_workbook_rebuilds_the_index() {
    let server = serving(vec![], vec![]);
    let directory = Directory::new();
    directory.seed(MOBCAT_FILE, MOBCAT);
    directory.seed(SYNOPSIS_FILE, WORKBOOK);
    let client = client(&server, &directory);
    lookup(&client, "54530001").unwrap();
    let mut source = ZipArchive::new(std::io::Cursor::new(WORKBOOK)).unwrap();
    let mut shared = String::new();
    source
        .by_name("xl/sharedStrings.xml")
        .unwrap()
        .read_to_string(&mut shared)
        .unwrap();
    let edited = shared.replace("Fixture Studio", "Second Studio");
    directory.seed(
        SYNOPSIS_FILE,
        &rewrite_workbook(&[("xl/sharedStrings.xml", Some(&edited))]),
    );

    let info = lookup(&client, "54530001").unwrap().unwrap();

    assert_eq!(info.developer.as_deref(), Some("Second Studio"));
}

#[test]
fn redirects_are_followed_only_on_the_same_origin() {
    let elsewhere = healthy();
    let location: &'static str =
        Box::leak(format!("Location: {}/db\r\n", elsewhere.base).into_boxed_str());
    let server = serving(vec![Reply::Status("302 Found", location)], vec![]);
    assert!(lookup(&client(&server, &Directory::new()), "54530001").is_err());
    assert_eq!(elsewhere.total(), 0);

    let server = Server::start(vec![
        (
            "/db",
            vec![Reply::Status("302 Found", "Location: /moved\r\n")],
        ),
        ("/moved", vec![Reply::Ok(MOBCAT.to_vec())]),
        ("/xlsx", vec![Reply::Ok(WORKBOOK.to_vec())]),
    ]);
    assert!(lookup(&client(&server, &Directory::new()), "54530001")
        .unwrap()
        .is_some());
}

#[test]
fn concurrent_lookups_download_each_source_once() {
    let server = healthy();
    let directory = Directory::new();
    let client = client(&server, &directory);
    let found = AtomicUsize::new(0);

    thread::scope(|scope| {
        for _ in 0..4 {
            scope.spawn(|| {
                if lookup(&client, "54530001").unwrap().is_some() {
                    found.fetch_add(1, Ordering::Relaxed);
                }
            });
        }
    });

    assert_eq!(found.load(Ordering::Relaxed), 4);
    assert_eq!(server.total(), 2);
}

#[test]
fn titles_match_across_region_language_article_and_punctuation() {
    for (left, right) in [
        ("The Fixture Quest (USA)", "Fixture Quest"),
        ("Fixture: Quest! (En,Fr,De)", "fixture quest"),
        ("Fixture  Quest (Rev 2)", "FIXTURE QUEST"),
        ("Fixture Quest (Europe) (En)", "Fixture Quest"),
    ] {
        assert_eq!(
            titles::normalize_synopsis_title(left),
            titles::normalize_synopsis_title(right),
            "{left}"
        );
    }
    assert_ne!(
        titles::normalize_synopsis_title("Fixture Quest 2"),
        titles::normalize_synopsis_title("Fixture Quest")
    );
    assert_eq!(
        titles::clean_display_name("Fixture Quest (Disc 1)"),
        "Fixture Quest (Disc 1)"
    );
}

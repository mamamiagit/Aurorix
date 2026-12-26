//! Shared HTTP safety and retry policy for Rust provider clients.
//!
//! The blocking client can observe cancellation between requests and while waiting for retry
//! backoff. An in-flight request is bounded by the configured connect/overall timeout. Immediate
//! interruption of an in-flight socket operation requires an async transport and is not claimed.
use crate::{AssetError, Result};
use reqwest::{
    blocking::{Client, Response},
    header::RETRY_AFTER,
    StatusCode, Url,
};
use std::{
    io::Read,
    net::IpAddr,
    sync::{
        atomic::{AtomicBool, Ordering},
        Arc,
    },
    thread,
    time::{Duration, SystemTime},
};

pub const DEFAULT_CONNECT_TIMEOUT: Duration = Duration::from_secs(5);
pub const DEFAULT_REQUEST_TIMEOUT: Duration = Duration::from_secs(15);
pub const DEFAULT_MAX_ATTEMPTS: usize = 3;
pub const DEFAULT_INITIAL_BACKOFF: Duration = Duration::from_millis(200);
pub const DEFAULT_MAX_BACKOFF: Duration = Duration::from_secs(2);

#[derive(Clone, Debug)]
pub struct CancellationFlag(Arc<AtomicBool>);

impl Default for CancellationFlag {
    fn default() -> Self {
        Self::new()
    }
}

impl CancellationFlag {
    pub fn new() -> Self {
        Self(Arc::new(AtomicBool::new(false)))
    }

    /// Wraps an application's existing cancellation flag so UI cancellation and provider
    /// backoff share one atomic state.
    pub fn from_shared(flag: Arc<AtomicBool>) -> Self {
        Self(flag)
    }

    pub fn cancel(&self) {
        self.0.store(true, Ordering::Release);
    }

    pub fn is_cancelled(&self) -> bool {
        self.0.load(Ordering::Acquire)
    }

    pub fn check(&self) -> Result<()> {
        if self.is_cancelled() {
            Err(AssetError::Online("HTTP request cancelled".into()))
        } else {
            Ok(())
        }
    }
}

#[derive(Clone, Copy, Debug)]
pub struct RetryPolicy {
    pub max_attempts: usize,
    pub initial_backoff: Duration,
    pub max_backoff: Duration,
}

impl Default for RetryPolicy {
    fn default() -> Self {
        Self {
            max_attempts: DEFAULT_MAX_ATTEMPTS,
            initial_backoff: DEFAULT_INITIAL_BACKOFF,
            max_backoff: DEFAULT_MAX_BACKOFF,
        }
    }
}

impl RetryPolicy {
    fn attempts(self) -> usize {
        self.max_attempts.clamp(1, 5)
    }

    pub fn delay_for_retry(self, retry_index: usize) -> Duration {
        let multiplier = 1u32
            .checked_shl(retry_index.min(16) as u32)
            .unwrap_or(u32::MAX);
        self.initial_backoff
            .saturating_mul(multiplier)
            .min(self.max_backoff)
    }
}

pub fn build_client(
    connect_timeout: Duration,
    request_timeout: Duration,
    user_agent: &str,
) -> Result<Client> {
    if connect_timeout.is_zero() || request_timeout.is_zero() || user_agent.trim().is_empty() {
        return Err(AssetError::Online(
            "HTTP connect timeout, request timeout, and user agent must be valid".into(),
        ));
    }
    Client::builder()
        .connect_timeout(connect_timeout)
        .timeout(request_timeout)
        .redirect(reqwest::redirect::Policy::none())
        .user_agent(user_agent)
        .build()
        .map_err(|_| AssetError::Online("could not create the HTTP client".into()))
}

fn is_loopback(host: &str) -> bool {
    host.eq_ignore_ascii_case("localhost")
        || host
            .parse::<IpAddr>()
            .is_ok_and(|address| address.is_loopback())
}

/// Validates a provider URL before network access. Production URLs must use HTTPS. Plain HTTP
/// and custom ports are only accepted for loopback test servers.
pub fn validate_provider_url(url: &Url) -> Result<()> {
    let Some(host) = url.host_str() else {
        return Err(AssetError::Online(
            "provider URL must include a host".into(),
        ));
    };
    if !url.username().is_empty() || url.password().is_some() {
        return Err(AssetError::Online(
            "provider URL must not contain embedded credentials".into(),
        ));
    }
    let loopback = is_loopback(host);
    if url.scheme() != "https" && !(url.scheme() == "http" && loopback) {
        return Err(AssetError::Online(
            "provider requests must use HTTPS".into(),
        ));
    }
    if url.port().is_some() && !loopback {
        return Err(AssetError::Online(
            "custom ports are only permitted for loopback test servers".into(),
        ));
    }
    Ok(())
}

pub fn is_retryable_status(status: StatusCode) -> bool {
    matches!(status.as_u16(), 408 | 425 | 429 | 500 | 502 | 503 | 504)
}

fn is_retryable_error(error: &reqwest::Error) -> bool {
    error.is_timeout() || error.is_connect()
}

fn parse_retry_after(value: &str, maximum: Duration) -> Option<Duration> {
    if let Ok(seconds) = value.parse::<u64>() {
        return Some(Duration::from_secs(seconds).min(maximum));
    }
    let retry_at = httpdate::parse_http_date(value).ok()?;
    let delay = retry_at
        .duration_since(SystemTime::now())
        .unwrap_or(Duration::ZERO);
    Some(delay.min(maximum))
}

fn retry_after(response: &Response, maximum: Duration) -> Option<Duration> {
    response
        .headers()
        .get(RETRY_AFTER)
        .and_then(|value| value.to_str().ok())
        .and_then(|value| parse_retry_after(value, maximum))
}

fn wait_for_retry(delay: Duration, cancelled: &CancellationFlag) -> Result<()> {
    let step = Duration::from_millis(10);
    let mut waited = Duration::ZERO;
    while waited < delay {
        cancelled.check()?;
        let remaining = delay.saturating_sub(waited);
        let sleep = remaining.min(step);
        thread::sleep(sleep);
        waited = waited.saturating_add(sleep);
    }
    cancelled.check()
}

/// Sends an HTTPS GET with explicit retry classification, bounded exponential backoff,
/// Retry-After support, and cancellation checks. Automatic redirects are disabled by the
/// client builder. Redirect targets must be validated by the provider-specific allow-list.
pub fn send_get_with_retry(
    client: &Client,
    url: &Url,
    policy: RetryPolicy,
    cancelled: &CancellationFlag,
) -> Result<Response> {
    validate_provider_url(url)?;
    let attempts = policy.attempts();
    for attempt in 0..attempts {
        cancelled.check()?;
        match client.get(url.clone()).send() {
            Ok(response) if is_retryable_status(response.status()) && attempt + 1 < attempts => {
                let delay = retry_after(&response, policy.max_backoff)
                    .unwrap_or_else(|| policy.delay_for_retry(attempt));
                drop(response);
                wait_for_retry(delay, cancelled)?;
            }
            Ok(response) => return Ok(response),
            Err(error) if is_retryable_error(&error) && attempt + 1 < attempts => {
                wait_for_retry(policy.delay_for_retry(attempt), cancelled)?;
            }
            Err(error) => {
                let reason = if error.is_timeout() {
                    "timeout or connection failure"
                } else if error.is_connect() {
                    "connection failure"
                } else {
                    "transport failure"
                };
                return Err(AssetError::Online(format!(
                    "HTTP GET failed after {} attempt(s): {reason}",
                    attempt + 1
                )));
            }
        }
    }
    Err(AssetError::Online(format!(
        "HTTP GET exhausted its {attempts}-attempt retry policy"
    )))
}

/// Reads a response body without exceeding the configured byte cap, even when Content-Length
/// is missing or the server streams more bytes than declared.
pub fn read_response_limited(response: Response, max_bytes: usize) -> Result<Vec<u8>> {
    if max_bytes == 0 {
        return Err(AssetError::Online(
            "HTTP response size limit must be greater than zero".into(),
        ));
    }
    if response
        .content_length()
        .is_some_and(|length| length > max_bytes as u64)
    {
        return Err(AssetError::Online(format!(
            "response exceeded the {max_bytes}-byte size limit"
        )));
    }
    let mut bytes = Vec::with_capacity(max_bytes.min(64 * 1024));
    response
        .take(max_bytes as u64 + 1)
        .read_to_end(&mut bytes)
        .map_err(|_| AssetError::Online("could not read HTTP response body".into()))?;
    if bytes.len() > max_bytes {
        return Err(AssetError::Online(format!(
            "response exceeded the {max_bytes}-byte size limit"
        )));
    }
    Ok(bytes)
}

#[cfg(test)]
mod tests {
    use super::*;
    use std::{
        io::{Read, Write},
        net::TcpListener,
        thread,
    };

    fn serve_responses(
        responses: Vec<(u16, &'static str, &'static [u8])>,
    ) -> (Url, thread::JoinHandle<()>) {
        let listener = TcpListener::bind("127.0.0.1:0").unwrap();
        let address = listener.local_addr().unwrap();
        let worker = thread::spawn(move || {
            for (status, content_type, body) in responses {
                let (mut stream, _) = listener.accept().unwrap();
                let mut request = [0u8; 2048];
                let _ = stream.read(&mut request);
                let reason = match status {
                    200 => "OK",
                    302 => "Found",
                    404 => "Not Found",
                    429 => "Too Many Requests",
                    500 => "Internal Server Error",
                    503 => "Service Unavailable",
                    _ => "Response",
                };
                let header = format!(
                    "HTTP/1.1 {status} {reason}\r\nContent-Type: {content_type}\r\nContent-Length: {}\r\nConnection: close\r\n\r\n",
                    body.len()
                );
                stream.write_all(header.as_bytes()).unwrap();
                stream.write_all(body).unwrap();
            }
        });
        (
            Url::parse(&format!("http://{address}/test?token=not-logged")).unwrap(),
            worker,
        )
    }

    #[test]
    fn provider_url_policy_requires_https_except_for_loopback_fixtures() {
        assert!(
            validate_provider_url(&Url::parse("https://provider.example/path").unwrap()).is_ok()
        );
        assert!(validate_provider_url(&Url::parse("http://127.0.0.1:12345/test").unwrap()).is_ok());
        for value in [
            "http://provider.example/path",
            "https://user:secret@provider.example/path",
            "https://provider.example:8443/path",
            "file:///etc/passwd",
        ] {
            assert!(
                validate_provider_url(&Url::parse(value).unwrap()).is_err(),
                "{value}"
            );
        }
    }

    #[test]
    fn retry_after_supports_delta_seconds_and_http_dates() {
        let maximum = Duration::from_secs(2);
        assert_eq!(parse_retry_after("10", maximum), Some(maximum));
        assert_eq!(parse_retry_after("0", maximum), Some(Duration::ZERO));

        let future = httpdate::fmt_http_date(SystemTime::now() + Duration::from_secs(10));
        assert_eq!(parse_retry_after(&future, maximum), Some(maximum));

        let past = httpdate::fmt_http_date(SystemTime::now() - Duration::from_secs(10));
        assert_eq!(parse_retry_after(&past, maximum), Some(Duration::ZERO));
        assert_eq!(parse_retry_after("not-a-date", maximum), None);
    }

    #[test]
    fn retry_status_classification_is_bounded_to_transient_responses() {
        for status in [408, 425, 429, 500, 502, 503, 504] {
            assert!(is_retryable_status(StatusCode::from_u16(status).unwrap()));
        }
        for status in [200, 301, 302, 400, 401, 403, 404, 422] {
            assert!(!is_retryable_status(StatusCode::from_u16(status).unwrap()));
        }
    }

    #[test]
    fn retry_backoff_grows_exponentially_and_is_capped() {
        let policy = RetryPolicy {
            max_attempts: 3,
            initial_backoff: Duration::from_millis(100),
            max_backoff: Duration::from_millis(250),
        };
        assert_eq!(policy.delay_for_retry(0), Duration::from_millis(100));
        assert_eq!(policy.delay_for_retry(1), Duration::from_millis(200));
        assert_eq!(policy.delay_for_retry(2), Duration::from_millis(250));
    }

    #[test]
    fn retries_transient_server_responses_then_returns_success() {
        let (url, worker) = serve_responses(vec![
            (503, "text/plain", b"try later"),
            (200, "application/json", b"{\"ok\":true}"),
        ]);
        let client = build_client(
            Duration::from_secs(2),
            Duration::from_secs(2),
            "Aurorix-HTTP-Tests",
        )
        .unwrap();
        let policy = RetryPolicy {
            max_attempts: 2,
            initial_backoff: Duration::from_millis(1),
            max_backoff: Duration::from_millis(5),
        };

        let response =
            send_get_with_retry(&client, &url, policy, &CancellationFlag::new()).unwrap();

        assert_eq!(response.status(), StatusCode::OK);
        worker.join().unwrap();
    }

    #[test]
    fn exhausted_transient_response_is_returned_without_unbounded_retries() {
        let (url, worker) = serve_responses(vec![
            (503, "text/plain", b"try later"),
            (503, "text/plain", b"try later"),
        ]);
        let client = build_client(
            Duration::from_secs(2),
            Duration::from_secs(2),
            "Aurorix-HTTP-Tests",
        )
        .unwrap();
        let policy = RetryPolicy {
            max_attempts: 2,
            initial_backoff: Duration::from_millis(1),
            max_backoff: Duration::from_millis(5),
        };

        let response =
            send_get_with_retry(&client, &url, policy, &CancellationFlag::new()).unwrap();

        assert_eq!(response.status(), StatusCode::SERVICE_UNAVAILABLE);
        worker.join().unwrap();
    }

    #[test]
    fn cancellation_during_backoff_stops_before_another_request() {
        let (url, worker) = serve_responses(vec![(503, "text/plain", b"try later")]);
        let client = build_client(
            Duration::from_secs(2),
            Duration::from_secs(2),
            "Aurorix-HTTP-Tests",
        )
        .unwrap();
        let cancelled = CancellationFlag::new();
        let cancel_after = cancelled.clone();
        thread::spawn(move || {
            thread::sleep(Duration::from_millis(30));
            cancel_after.cancel();
        });
        let policy = RetryPolicy {
            max_attempts: 3,
            initial_backoff: Duration::from_millis(300),
            max_backoff: Duration::from_millis(300),
        };

        let error = send_get_with_retry(&client, &url, policy, &cancelled).unwrap_err();

        assert!(error.to_string().contains("cancelled"));
        worker.join().unwrap();
    }

    #[test]
    fn response_reader_enforces_actual_body_size_and_not_only_content_length() {
        let (url, worker) = serve_responses(vec![(200, "image/png", b"123456789")]);
        let client = build_client(
            Duration::from_secs(2),
            Duration::from_secs(2),
            "Aurorix-HTTP-Tests",
        )
        .unwrap();
        let response = client.get(url).send().unwrap();

        let error = read_response_limited(response, 8).unwrap_err();

        assert!(error.to_string().contains("8-byte size limit"));
        worker.join().unwrap();
    }

    #[test]
    fn redirects_are_not_followed_automatically() {
        let target = TcpListener::bind("127.0.0.1:0").unwrap();
        target.set_nonblocking(true).unwrap();
        let target_address = target.local_addr().unwrap();
        let (url, worker) = serve_responses(vec![(302, "text/plain", b"")]);
        let client = build_client(
            Duration::from_secs(2),
            Duration::from_secs(2),
            "Aurorix-HTTP-Tests",
        )
        .unwrap();
        // This response is deliberately only a 302. The redirect target is never contacted.
        let response = send_get_with_retry(
            &client,
            &url,
            RetryPolicy {
                max_attempts: 1,
                ..RetryPolicy::default()
            },
            &CancellationFlag::new(),
        )
        .unwrap();

        assert_eq!(response.status(), StatusCode::FOUND);
        assert!(matches!(
            target.accept(),
            Err(error) if error.kind() == std::io::ErrorKind::WouldBlock
        ));
        let _ = target_address;
        worker.join().unwrap();
    }

    #[test]
    fn transport_errors_do_not_echo_query_secrets() {
        let listener = TcpListener::bind("127.0.0.1:0").unwrap();
        let address = listener.local_addr().unwrap();
        drop(listener);
        let url = Url::parse(&format!("http://{address}/private?token=do-not-log")).unwrap();
        let client = build_client(
            Duration::from_secs(1),
            Duration::from_secs(1),
            "Aurorix-HTTP-Tests",
        )
        .unwrap();
        let error = send_get_with_retry(
            &client,
            &url,
            RetryPolicy {
                max_attempts: 1,
                ..RetryPolicy::default()
            },
            &CancellationFlag::new(),
        )
        .unwrap_err();
        assert!(!error.to_string().contains("do-not-log"));
        assert!(!error.to_string().contains("private"));
    }
}

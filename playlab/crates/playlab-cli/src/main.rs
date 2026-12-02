// SPDX-License-Identifier: Apache-2.0
//! PlayLab developer CLI.
//!
//! `playlab-cli rng-vectors <splitmix64.json>` checks playlab-core against the C# Tier-1 vectors.
//! Expected schema (P1-A writes the file; see README):
//! `{ "cases": [ { "seed": U64, "draws": [U64...], "unitIntervals": [F64...]?, "unitIntervalsBits": [HEX...]? } ] }`
//! where U64 is a JSON integer, a decimal string or a `0x` hex string, and every list is the
//! sequence produced by a fresh `SplitMix64(seed)` (`Next()` / `NextUnitInterval()`).
#![forbid(unsafe_code)]

use playlab_core::rng::{DrawSite, SplitMix64};
use serde_json::Value;
use std::process::ExitCode;

fn main() -> ExitCode {
    let args: Vec<String> = std::env::args().skip(1).collect();
    match args.as_slice() {
        [cmd, path] if cmd == "rng-vectors" => match std::fs::read_to_string(path)
            .map_err(|e| format!("read {path}: {e}"))
            .and_then(|text| verify_rng_vectors(&text))
        {
            Ok(summary) => {
                println!("rng-vectors OK: {summary}");
                ExitCode::SUCCESS
            }
            Err(e) => {
                eprintln!("rng-vectors FAILED: {e}");
                ExitCode::FAILURE
            }
        },
        _ => {
            eprintln!("usage: playlab-cli rng-vectors <path-to-splitmix64.json>");
            ExitCode::from(2)
        }
    }
}

fn verify_rng_vectors(text: &str) -> Result<String, String> {
    let doc: Value = serde_json::from_str(text).map_err(|e| format!("invalid JSON: {e}"))?;
    let cases = doc["cases"]
        .as_array()
        .filter(|c| !c.is_empty())
        .ok_or("missing or empty \"cases\" array")?;
    let (mut draws, mut units) = (0usize, 0usize);
    for (i, case) in cases.iter().enumerate() {
        let seed = parse_u64(&case["seed"]).map_err(|e| format!("case {i} seed: {e}"))?;
        let ctx = |k: &str, j: usize| format!("case {i} (seed {seed:#018x}) {k}[{j}]");

        let expected = case["draws"]
            .as_array()
            .ok_or(format!("case {i}: missing \"draws\""))?;
        let mut rng = SplitMix64::new(seed);
        for (j, want) in expected.iter().enumerate() {
            let want = parse_u64(want).map_err(|e| format!("{}: {e}", ctx("draws", j)))?;
            let got = rng.next_u64(DrawSite::VectorCheck, None);
            if got != want {
                return Err(format!(
                    "{}: expected {want:#018x}, got {got:#018x}",
                    ctx("draws", j)
                ));
            }
        }
        draws += expected.len();

        for key in ["unitIntervals", "unitIntervalsBits"] {
            let Some(list) = case.get(key) else { continue };
            let list = list
                .as_array()
                .ok_or(format!("case {i}: \"{key}\" is not an array"))?;
            let mut rng = SplitMix64::new(seed);
            for (j, want) in list.iter().enumerate() {
                let want = if key == "unitIntervals" {
                    want.as_f64()
                        .map(f64::to_bits)
                        .ok_or("not a number".to_string())
                } else {
                    want.as_str()
                        .ok_or("not a string".to_string())
                        .and_then(parse_hex)
                }
                .map_err(|e| format!("{}: {e}", ctx(key, j)))?;
                let got = rng
                    .next_unit_interval(DrawSite::VectorCheck, None)
                    .to_bits();
                if got != want {
                    return Err(format!(
                        "{}: expected bits {want:016x}, got {got:016x}",
                        ctx(key, j)
                    ));
                }
            }
            units += list.len();
        }
    }
    Ok(format!(
        "{} cases, {draws} draws, {units} unit intervals",
        cases.len()
    ))
}

fn parse_u64(v: &Value) -> Result<u64, String> {
    match v {
        Value::Number(n) => n.as_u64().ok_or(format!("{n} is not a u64")),
        Value::String(s) if s.starts_with("0x") || s.starts_with("0X") => parse_hex(s),
        Value::String(s) => s.parse().map_err(|e| format!("{s:?}: {e}")),
        _ => Err(format!("expected u64, got {v}")),
    }
}

fn parse_hex(s: &str) -> Result<u64, String> {
    let digits = s.trim_start_matches("0x").trim_start_matches("0X");
    u64::from_str_radix(digits, 16).map_err(|e| format!("{s:?}: {e}"))
}

#[cfg(test)]
mod tests {
    use super::verify_rng_vectors;

    // Values computed independently (Node BigInt reimplementation of SplitMix64).
    const FIXTURE: &str = r#"{
      "algorithm": "splitmix64-v1",
      "cases": [
        { "seed": 0,
          "draws": ["0xE220A8397B1DCDAF", "0x6E789E6AA1B965F4", "0x06C45D188009454F"],
          "unitIntervals": [0.8833108082136426],
          "unitIntervalsBits": ["3fec4415072f63b9"] },
        { "seed": "18446744073709551615",
          "draws": [16490336266968443936, "0xE99FF867DBF682C9"],
          "unitIntervals": [0.8939429202831845] }
      ]
    }"#;

    #[test]
    fn accepts_matching_fixture() {
        assert_eq!(
            verify_rng_vectors(FIXTURE).unwrap(),
            "2 cases, 5 draws, 3 unit intervals"
        );
    }

    #[test]
    fn rejects_wrong_draw() {
        let bad = FIXTURE.replace("0x6E789E6AA1B965F4", "0x6E789E6AA1B965F5");
        assert!(verify_rng_vectors(&bad).unwrap_err().contains("draws[1]"));
    }

    #[test]
    fn rejects_wrong_unit_interval_bits_and_malformed_input() {
        let bad = FIXTURE.replace("3fec4415072f63b9", "3fec4415072f63ba");
        assert!(
            verify_rng_vectors(&bad)
                .unwrap_err()
                .contains("unitIntervalsBits[0]")
        );
        let bad = FIXTURE.replace("0.8939429202831845", "0.8939429202831846");
        assert!(
            verify_rng_vectors(&bad)
                .unwrap_err()
                .contains("unitIntervals[0]")
        );
        assert!(verify_rng_vectors("{}").is_err());
        assert!(verify_rng_vectors(r#"{"cases":[{"seed":-1,"draws":[]}]}"#).is_err());
    }
}

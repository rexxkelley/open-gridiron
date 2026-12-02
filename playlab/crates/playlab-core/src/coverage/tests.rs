// SPDX-License-Identifier: Apache-2.0

use alloc::vec;

use super::*;

const COVER_1: &str = include_str!("../../../../content/coverages/cover-1.json");
const COVER_3_MATCH: &str = include_str!("../../../../content/coverages/cover-3-match.json");
const QUARTERS: &str = include_str!("../../../../content/coverages/quarters.json");

fn cover_1() -> CoverageDocument {
    load_coverage(COVER_1.as_bytes()).unwrap()
}

#[test]
fn loads_and_round_trips_all_three_authored_examples() {
    for (id, json) in [
        ("cover-1", COVER_1),
        ("cover-3-match", COVER_3_MATCH),
        ("quarters", QUARTERS),
    ] {
        let coverage = load_coverage(json.as_bytes()).unwrap_or_else(|error| {
            panic!("{id}: {error:?}");
        });
        assert_eq!(coverage.id, id);
        coverage
            .validate_for(CoverageFormat::Pro11, &Ruleset::pro_2025())
            .unwrap();
        assert_eq!(
            coverage
                .checks
                .iter()
                .map(|check| check.distribution)
                .collect::<Vec<_>>(),
            [
                Distribution {
                    call_side: 2,
                    away_side: 2,
                    backfield: 1
                },
                Distribution {
                    call_side: 3,
                    away_side: 1,
                    backfield: 1
                },
                Distribution {
                    call_side: 3,
                    away_side: 2,
                    backfield: 0
                },
            ]
        );
        let encoded = serde_json::to_vec(&coverage).unwrap();
        assert_eq!(load_coverage(&encoded), Ok(coverage));
    }
}

#[test]
fn rejects_json_shape_and_size_errors() {
    for malformed in [
        COVER_1.replace(
            "\"schemaVersion\": 2,",
            "\"schemaVersion\": 2, \"schemaVersion\": 2,",
        ),
        COVER_1.replace(
            "\"technique\": \"Off\",",
            "\"technique\": \"Off\",\"unknown\":true,",
        ),
        COVER_1.replace(
            "\"kind\": \"Backfield\",",
            "\"kind\": \"Backfield\",\"side\":\"Call\",",
        ),
    ] {
        assert_eq!(
            load_coverage(malformed.as_bytes()).unwrap_err().code,
            CoverageErrorCode::MalformedJson,
        );
    }
    assert_eq!(
        load_coverage(&vec![b' '; crate::schema::MAXIMUM_DOCUMENT_BYTES + 1])
            .unwrap_err()
            .code,
        CoverageErrorCode::DocumentTooLarge,
    );
}

#[test]
fn rejects_wrong_ruleset_even_when_roster_count_matches() {
    let mut changed = Ruleset::pro_2025();
    changed.hash_inset_from_sideline_meters -= 1.0;
    assert_eq!(
        cover_1()
            .validate_for(CoverageFormat::Pro11, &changed)
            .unwrap_err()
            .code,
        CoverageErrorCode::InapplicableRuleset,
    );
    assert_eq!(
        cover_1()
            .validate_for(CoverageFormat::College11, &Ruleset::pro_2025())
            .unwrap_err()
            .code,
        CoverageErrorCode::InapplicableRuleset,
    );
}

#[test]
fn verifies_exactly_one_primary_read_per_eligible_number() {
    let mut document = cover_1();
    let zone = document.checks[0].assignments[10].job.clone();
    document.checks[0].assignments[4].job = zone;
    assert_eq!(
        document.validate().unwrap_err(),
        CoverageError {
            code: CoverageErrorCode::MissingPrimaryRead,
            check_index: Some(0),
            slot: None,
        },
    );
    document.checks[0].assignments[4].job = document.checks[0].assignments[5].job.clone();
    assert_eq!(
        document.validate().unwrap_err().code,
        CoverageErrorCode::DuplicatePrimaryRead,
    );

    let Job::Man(man) = &mut document.checks[0].assignments[4].job else {
        panic!("expected man job");
    };
    man.target = ReceiverKey::Backfield { number: 0 };
    assert_eq!(
        document.validate().unwrap_err().code,
        CoverageErrorCode::InvalidReceiver,
    );
}

#[test]
fn requires_explicit_deep_sharing_even_for_different_intersecting_lanes() {
    let mut document = cover_1();
    let Job::Zone(low) = &mut document.checks[0].assignments[10].job else {
        panic!("expected zone job");
    };
    low.deep_lane = Some(DeepLane::CallHalf);
    assert_eq!(
        document.validate().unwrap_err().code,
        CoverageErrorCode::DeepOverlap,
    );
    document.checks[0].shared_deep.push(SharedDeep {
        first_slot: 9,
        second_slot: 10,
        reason: "Bracket through the middle third".into(),
    });
    assert_eq!(document.validate(), Ok(()));
    document.checks[0].shared_deep[0].second_slot = 8;
    assert_eq!(
        document.validate().unwrap_err().code,
        CoverageErrorCode::InvalidDeepShare,
    );
}

#[test]
fn validates_receiver_exchange_and_pressure_replacement_roles() {
    let mut document = cover_1();
    let first = ReceiverKey::Numbered {
        side: CoverageSide::Away,
        number: 2,
    };
    let flat = RouteRead {
        receiver: first,
        cue: RouteCue::Under,
    };
    document.checks[0]
        .exchanges
        .push(CoverageExchange::HandOff {
            from_slot: 4,
            to_slot: 10,
            when: flat,
        });
    assert_eq!(document.validate(), Ok(()));
    document.checks[0].exchanges[0] = CoverageExchange::HandOff {
        from_slot: 4,
        to_slot: 3,
        when: flat,
    };
    assert_eq!(
        document.validate().unwrap_err().code,
        CoverageErrorCode::InvalidExchange,
    );

    let check = &mut document.checks[0];
    check.exchanges.clear();
    check.assignments[4].job = check.assignments[10].job.clone();
    let Job::Zone(replacement) = &mut check.assignments[4].job else {
        panic!("expected zone job");
    };
    replacement.eyes = ZoneEyes::Hot;
    replacement.reads.push(first);
    check.pressure_replacements.push(PressureReplacement {
        blitzer_slot: 3,
        dropper_slot: 4,
        hot_read: first,
    });
    assert_eq!(document.validate(), Ok(()));
    document.checks[0].pressure_replacements[0].blitzer_slot = 8;
    assert_eq!(
        document.validate().unwrap_err().code,
        CoverageErrorCode::InvalidPressureReplacement,
    );
}

#[test]
fn rejects_shadowed_route_rules_and_nonfinite_landmarks() {
    let mut document = load_coverage(QUARTERS.as_bytes()).unwrap();
    let Job::Zone(flat) = &mut document.checks[0].assignments[4].job else {
        panic!("expected zone job");
    };
    flat.rules.push(flat.rules[0]);
    assert_eq!(
        document.validate().unwrap_err().code,
        CoverageErrorCode::InvalidRule,
    );

    let Job::Zone(flat) = &mut document.checks[0].assignments[4].job else {
        panic!("expected zone job");
    };
    flat.landmark.offset_outward_meters = f64::NAN;
    assert_eq!(
        document.validate().unwrap_err().code,
        CoverageErrorCode::InvalidLandmark,
    );
}

#[cfg(feature = "ts")]
#[test]
fn typescript_uses_the_serde_field_names_and_optional_arrays() {
    use ts_rs::{Config, TS};

    let config = Config::default();
    let check = CoverageCheck::decl(&config);
    assert!(check.contains("pressureReplacements?"), "{check}");
    let exchange = CoverageExchange::decl(&config);
    assert!(exchange.contains("fromSlot"), "{exchange}");
    assert!(exchange.contains("firstReceiver"), "{exchange}");
}

#[cfg(feature = "json-schema")]
#[test]
fn json_schema_uses_serde_field_names() {
    let schema = serde_json::to_value(schemars::schema_for!(CoverageDocument)).unwrap();
    assert!(schema["properties"]["schemaVersion"].is_object());
    let job = &schema["$defs"]["Job"];
    assert!(
        job["oneOf"].as_array().is_some_and(|variants| variants
            .iter()
            .any(|variant| variant["properties"]["kind"]["const"] == "Zone"
                && variant["properties"]["halfWidthMeters"].is_object())),
        "{job}"
    );
    assert!(
        schema["$defs"]["CoverageCheck"]["required"]
            .as_array()
            .unwrap()
            .iter()
            .all(|field| field != "pressureReplacements")
    );
}

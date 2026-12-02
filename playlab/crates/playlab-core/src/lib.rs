// SPDX-License-Identifier: Apache-2.0
//! Deterministic core of the PlayLab port of the OpenGridiron simulation.
//!
//! Rules: no `std`, no unsafe, no std float math (use [`num`]), no `mul_add`,
//! no hash maps. Enforced by `#![no_std]`, `forbid(unsafe_code)` and `clippy.toml`.
#![cfg_attr(not(feature = "ts"), no_std)]
#![forbid(unsafe_code)]

extern crate alloc;

pub mod ball;
pub mod catching;
pub mod coverage;
pub mod detcheck;
pub mod kernel;
pub mod locomotion;
pub mod math;
pub mod num;
pub mod passing_runtime;
pub mod possession;
pub mod quarterback;
pub mod rng;
pub mod ruleset;
pub mod schema;

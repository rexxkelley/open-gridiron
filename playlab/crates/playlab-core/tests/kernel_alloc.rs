// SPDX-License-Identifier: Apache-2.0
//! P2-2: stepping the kernel must not allocate. A counting global allocator (the only `unsafe`
//! here; core itself stays `forbid(unsafe_code)`) records every allocation during 600 ticks of
//! 22 moving players. This file holds a single test so no other test thread allocates meanwhile.

use playlab_core::kernel::{Kernel, MAX_PLAYERS, MoveIntent, PhysicalProperties, PlayerInit, Pose};
use playlab_core::math::LibmMath;
use playlab_core::num::{self, Vec2};
use std::alloc::{GlobalAlloc, Layout, System};
use std::sync::atomic::{AtomicUsize, Ordering};

struct Counting;

static ALLOCATIONS: AtomicUsize = AtomicUsize::new(0);

unsafe impl GlobalAlloc for Counting {
    unsafe fn alloc(&self, layout: Layout) -> *mut u8 {
        ALLOCATIONS.fetch_add(1, Ordering::SeqCst);
        unsafe { System.alloc(layout) }
    }
    unsafe fn dealloc(&self, ptr: *mut u8, layout: Layout) {
        unsafe { System.dealloc(ptr, layout) }
    }
    unsafe fn realloc(&self, ptr: *mut u8, layout: Layout, new_size: usize) -> *mut u8 {
        ALLOCATIONS.fetch_add(1, Ordering::SeqCst);
        unsafe { System.realloc(ptr, layout, new_size) }
    }
}

#[global_allocator]
static GLOBAL: Counting = Counting;

#[test]
fn stepping_22_players_for_600_ticks_allocates_nothing() {
    let players: [PlayerInit; MAX_PLAYERS] = core::array::from_fn(|i| {
        let n = i as i32 + 1;
        PlayerInit {
            entity_id: 100 - n,
            player_id: n,
            team_id: 1 + n % 2,
            pose: Pose {
                position: Vec2::new(i as f32 * 2.0 - 21.0, (i % 5) as f32 - 2.0),
                ..Pose::default()
            },
            physical: PhysicalProperties::WIDE_RECEIVER,
        }
    });
    let mut kernel = Kernel::new(&players, 60, Vec2::new(60.0, 30.0)).unwrap();
    let start: Vec<Pose> = (0..MAX_PLAYERS).map(|s| kernel.pose(s)).collect();
    let mut intents = [MoveIntent::default(); MAX_PLAYERS];

    let before = ALLOCATIONS.load(Ordering::SeqCst);
    assert!(before > 0, "counting allocator is not installed");
    for tick in 0..600usize {
        for (i, intent) in intents.iter_mut().enumerate() {
            // Cuts every 40 ticks, sprint on half the roster, a few facing locks.
            let phase = ((tick / 40 + i) % 8) as f32 * core::f32::consts::FRAC_PI_4;
            *intent = MoveIntent {
                longitudinal: num::cosf(phase),
                lateral: num::sinf(phase),
                sprint: i % 2 == 0,
                keep_facing: i % 7 == 0,
            };
        }
        kernel.step(&mut LibmMath, &intents).unwrap();
    }
    let allocations = ALLOCATIONS.load(Ordering::SeqCst) - before;

    assert_eq!(allocations, 0, "kernel step allocated");
    assert_eq!(kernel.tick(), 600);
    let moved = (0..MAX_PLAYERS)
        .filter(|&s| kernel.pose(s).position != start[s].position)
        .count();
    assert_eq!(moved, MAX_PLAYERS);
}

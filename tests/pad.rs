#[cfg(test)]
mod tests {
    use super::*;
    fn plain() -> Vec<u8> {
        vec![64; CROP]
    }
    fn synthetic() -> Vec<u8> {
        let mut b = plain();
        for (x, y, c) in [
            (224, 354, [25, 150, 75]),
            (184, 393, [25, 150, 75]),
            (308, 374, [180, 187, 190]),
            (288, 510, [211, 6, 6]),
            (328, 470, [211, 6, 6]),
            (432, 470, [5, 166, 230]),
            (204, 470, [255, 255, 255]),
            (432, 490, [5, 185, 230]),
        ] {
            let i = offset(x, y);
            b[i..i + 3].copy_from_slice(&c)
        }
        b
    }
    #[test]
    fn no_forged_grid_for_blank() {
        assert!(!home(&plain()));
        assert!(!home(&[]));
        assert!(!home(&vec![255; CROP]));
    }
    #[test]
    fn valid_grid() {
        let b = synthetic();
        assert!(home(&b));
        assert_eq!(free_slot(&b), 10);
        assert_eq!(focused(&b), None);
    }
    #[test]
    fn grid_not_overwritten() {
        let mut b = synthetic();
        for id in 10..16 {
            let (x, y) = pos(id);
            for j in y - 36..y + 36 {
                for i in x - 36..x + 36 {
                    b[offset(i, j)] = if i % 2 == 0 { 255 } else { 0 };
                }
            }
            assert_eq!(free_slot(&b), id + 1)
        }
    }
    #[test]
    fn focus_each_cell() {
        for id in 0..16 {
            let mut b = synthetic();
            let (x, y) = pos(id);
            for k in [0, 5, 10] {
                for (i, j) in [
                    (x - 43, y + k),
                    (x + 43, y + k),
                    (x + k, y - 48),
                    (x + k, y + 48),
                ] {
                    let p = offset(i, j);
                    b[p..p + 3].fill(247)
                }
            }
            assert_eq!(focused(&b), Some(id));
            unselect(&mut b, id);
            assert_eq!(focused(&b), None);
        }
    }
    #[test]
    fn entering_slot() {
        assert!(reaches(0, 10, LEFT));
        assert!(reaches(9, 10, RIGHT));
        assert!(reaches(6, 10, DOWN));
        assert!(!reaches(2, 10, DOWN));
        assert!(!reaches(0, 10, RIGHT));
        assert!(!reaches(1, 10, LEFT));
    }
    #[test]
    fn corners() {
        for x in [0, 511] {
            for y in [0, 1023] {
                cursor(&mut vec![0; LEN], x, y);
            }
        }
    }
    #[test]
    fn deterministic_neighbors_and_boundaries() {
        assert_eq!(neighbor(10, 10, LEFT), 9);
        assert_eq!(neighbor(10, 10, RIGHT), 10);
        assert_eq!(neighbor(10, 10, DOWN), 10);
        assert_eq!(neighbor(10, 10, UP), 6);
        for id in [6, 7] {
            assert!(reaches(id, 10, DOWN));
        }
        for slot in 10..16 {
            for id in 0..slot {
                for goal in [slot - 1, slot - 4] {
                    let mut cell = id;
                    for _ in 0..8 {
                        if cell == goal {
                            break;
                        }
                        cell = neighbor(cell, slot - 1, native_step(cell, goal, slot));
                    }
                    assert_eq!(cell, goal);
                }
            }
        }
    }
    fn button(s: &mut Input, pad: u32, keys: u32) -> bool {
        s.sample(pad, keys, 0., 0., 0., 0., true)
    }
    fn setup(id: usize) {
        let mut g = GRID_DATA.lock().unwrap();
        g.slot = 10;
        g.focus = Some(id);
        MODE.store(GRID, Relaxed);
        SEEN.store(ms(), Relaxed);
        RELEASE.store(false, Relaxed);
    }
    #[test]
    fn live_grid_path_from_all_entry_points() {
        for start in [0, 6, 7, 9] {
            for input in [true, false] {
                for dir in [UP, DOWN, LEFT, RIGHT, B] {
                    setup(start);
                    let mut s = Input::new();
                    let tap = |s: &mut Input, key| {
                        if input {
                            button(s, key, 0)
                        } else {
                            button(s, 0, key)
                        }
                    };
                    let ack = |s: &mut Input| {
                        for _ in 0..8 {
                            if s.target.is_none() {
                                break;
                            }
                            if s.forward != 0 {
                                let mut g = GRID_DATA.lock().unwrap();
                                g.focus = Some(neighbor(g.focus.unwrap(), 9, s.forward));
                            }
                            s.pulse_until = 0;
                            s.sent_from = None;
                            button(s, 0, 0);
                        }
                        assert_eq!(s.target, None);
                    };
                    assert!(tap(
                        &mut s,
                        match start {
                            0 => LEFT,
                            9 => RIGHT,
                            _ => DOWN,
                        }
                    ));
                    ack(&mut s);
                    assert_eq!(mode(), PICK);
                    button(&mut s, 0, 0);
                    assert!(tap(&mut s, dir));
                    if dir == B {
                        assert_eq!(s.forward, B);
                        assert_eq!(mode(), PICK);
                        close_app(OFF);
                        button(&mut s, 0, 0);
                    } else {
                        ack(&mut s);
                        let goal = neighbor(10, 10, dir);
                        assert_eq!(mode(), if goal == 10 { PICK } else { GRID });
                        assert_eq!(GRID_DATA.lock().unwrap().focus, Some(goal.min(9)));
                    }
                }
            }
        }
        close_app(OFF);
        RELEASE.store(false, Relaxed);
    }
    #[test]
    fn pad_keyboard_and_dismissal() {
        let mut s = Input::new();
        setup(9);
        assert!(button(&mut s, 0, RIGHT));
        assert_eq!(mode(), PICK);
        assert!(button(&mut s, 0, 0));
        s.pending = B;
        assert!(button(&mut s, 0, 0));
        assert_eq!(s.forward, B);
        close_app(OFF);
        button(&mut s, 0, 0);
        MODE.store(WEB, Relaxed);
        SEEN.store(ms(), Relaxed);
        let (tx, rx) = sync_channel(10);
        *TX.lock().unwrap() = Some(tx);
        assert!(button(&mut s, A, 0));
        assert!(button(&mut s, 0, 0));
        assert!(button(&mut s, DOWN, 0));
        assert_eq!(rx.try_recv().unwrap(),"pad");
        assert!(rx.try_recv().unwrap().starts_with("down "));
        assert!(rx.try_recv().unwrap().starts_with("up "));
        assert!(rx.try_recv().unwrap().starts_with("wheel "));
        assert!(button(&mut s, B, 0));
        assert_eq!(mode(), PICK);
        close_app(OFF);
        assert_eq!(mode(), OFF);
    }
    #[test]
    fn alternate_wallpapers_outside_text_unchanged() {
        for seed in [0u32, 33, 247, 90] {
            let mut raw = vec![0u8; CROP];
            for (i, p) in raw.chunks_exact_mut(4).enumerate() {
                p.copy_from_slice(&[
                    (i as u32 * 31 + seed) as u8,
                    (i as u32 * 7 + seed) as u8,
                    seed as u8,
                    255,
                ]);
            }
            let before = raw.clone();
            caption(&mut raw, &vec![0; CAPTION]);
            for i in 0..CROP / 4 {
                if (181..=330).contains(&(i % W)) && (868..904).contains(&(i / W + TOP)) {
                    continue;
                }
                assert_eq!(raw[4 * i..][..4], before[4 * i..][..4]);
            }
        }
    }
    #[test]
    fn optional_real_native_caption() {
        let Some(var) = std::env::var_os("PD_TEST_NATIVE") else {
            return;
        };
        let root = PathBuf::from(var);
        let raw = std::fs::read(root.join("settings.rgba")).unwrap();
        let other = std::fs::read(root.join("messages.rgba")).unwrap();
        let art = std::fs::read(root.join("atlas.rgba")).unwrap();
        let mut idle = Vec::new();
        remember_idle(&other, 9, &mut idle);
        assert_eq!(focused(&raw), Some(9));
        let mut b = raw.clone();
        move_focus(&mut b, 10, 9, &idle, &art);
        caption(&mut b, &art[2 * ICON..]);
        assert_eq!(focused(&b), Some(10));
        for y in 308..932 {
            for x in 0..512 {
                let p = offset(x, y);
                if (152..256).contains(&x) && (556..660).contains(&y) {
                    assert_eq!(b[p..p + 4], other[p..p + 4], "idle icon at {x},{y}");
                } else if !((256..360).contains(&x) && (556..660).contains(&y))
                    && !((181..=330).contains(&x) && (868..904).contains(&y))
                {
                    assert_eq!(b[p..p + 4], raw[p..p + 4], "unexpected change {x},{y}");
                }
            }
        }

        // Exercise the same compositor as the add-on. The expected pixels
        // above come from a single application of the selected tile.
        assert!(APP.set(App { path: root.join("unused"), art: art.clone() }).is_ok());
        let saved_count = COUNT.swap(1, Relaxed);
        let saved_active = ACTIVE.swap(0, Relaxed);
        let saved_room = ROOM.swap(6, Relaxed);
        let saved_grid = {
            let mut g = GRID_DATA.lock().unwrap();
            let saved = std::mem::take(&mut *g);
            g.slot = 10;
            g.key = 127;
            g.pixels = raw.clone();
            g.focus = Some(9);
            g.shown = Some(9);
            g.idle = idle.clone();
            saved
        };
        let saved_mode = MODE.load(Relaxed);
        let saved_seen = SEEN.load(Relaxed);
        let saved_tiles = std::mem::take(&mut *TILES.lock().unwrap());
        for (frame, id, _t) in [
            (0, 9, 10),
            (1, 10, 20),
            (2, 10, 75),
            (3, 10, 128),
            (4, 10, 185),
            (5, 10, 235),
            (6, 9, 245),
            (7, 9, 360),
            (8, 9, 460),
        ] {
            let mut base = raw.clone();
            overlay(&mut base, &art, TILE, TILE, 256, 556 - TOP);
            let final_view = if id == 10 { &b } else { &base };
            let mut out = vec![0u8; CROP];
            MODE.store(if id == 10 { PICK } else { GRID }, Relaxed);
            SEEN.store(ms(), Relaxed);
            assert_eq!(paint(127, frame, out.as_mut_ptr(), out.len()), 1);
            assert_eq!(focused(&out), Some(id));
            assert!(out.as_slice() == final_view.as_slice());
            assert!(out[..offset(0, 546)] == raw[..offset(0, 546)]);
            std::fs::write(root.join(format!("frame{frame}.rgba")), out).unwrap();
        }
        MODE.store(saved_mode, Relaxed);
        SEEN.store(saved_seen, Relaxed);
        ACTIVE.store(saved_active, Relaxed);
        COUNT.store(saved_count, Relaxed);
        ROOM.store(saved_room, Relaxed);
        *TILES.lock().unwrap() = saved_tiles;
        *GRID_DATA.lock().unwrap() = saved_grid;
        std::fs::write(root.join("browser.rgba"), b).unwrap();
    }
    #[test]
    fn optional_local_surface() {
        if let Some(p) = std::env::var_os("PD_TEST_RGBA") {
            let raw = std::fs::read(p).unwrap();
            let b = &raw[TOP * 2048..][..CROP];
            assert!(home(b));
            assert_eq!(focused(b), Some(0));
            assert_eq!(free_slot(b), 10);
        }
    }

    #[test]
    fn cursor_is_web_only_and_expires() {
        let v = (120u64 << 32) | 1;
        for m in [OFF, GRID, PICK] {
            assert!(!pointer_visible(m, v, 121));
        }
        assert!(pointer_visible(WEB, v, 1269));
        assert!(!pointer_visible(WEB, v, 1270));
        assert!(!pointer_visible(WEB, 0, 120));
    }
    #[test]
    fn shortcuts_are_explicit() {
        assert_eq!(shortcut(86), Some("paste"));
        assert_eq!(shortcut(67), Some("copy"));
        assert_eq!(shortcut(88), Some("cut"));
        assert_eq!(shortcut(65), Some("selectAll"));
        assert_eq!(shortcut(90), Some("undo"));
        assert_eq!(shortcut(89), Some("redo"));
        assert_eq!(shortcut(82), None);
    }
    #[test]
    fn pad_lost_focus_releases_drag() {
        MODE.store(WEB, Relaxed);
        SEEN.store(ms(), Relaxed);
        RELEASE.store(false, Relaxed);
        let (tx, rx) = sync_channel(10);
        *TX.lock().unwrap() = Some(tx);
        let mut s = Input::new();
        s.point(2., 2.);
        assert_ne!(CURSOR.load(Relaxed), 0);
        s.click(true);
        s.sample(0, 0, 0., 0., 0., 0., false);
        assert!(rx.try_iter().any(|e| e.starts_with("up ")));
        assert_eq!(CURSOR.load(Relaxed), 0);
        assert!(!s.pressed);
        close_app(OFF);
        RELEASE.store(false, Relaxed);
    }

    #[test]
    fn four_apps_and_back_to_native(){
        let mut i=Input::new();setup(9);
        ROOM.store(6,Relaxed);COUNT.store(4,Relaxed);ACTIVE.store(0,Relaxed);
        for (dir,want) in [(RIGHT,10),(RIGHT,11),(DOWN,13),(LEFT,12),(UP,8)] {
            button(&mut i,0,0);button(&mut i,dir,0);
            if want>=10{assert_eq!(mode(),PICK);assert_eq!(selected(10),want);}
            else{assert_eq!(i.target,Some(want));}
        }
        close_app(OFF);COUNT.store(1,Relaxed);ROOM.store(1,Relaxed);ACTIVE.store(0,Relaxed);
    }
    #[test]
    fn capacity_is_bounded(){
        for n in 10..16{for count in 1..=6{
            COUNT.store(count,Relaxed);ROOM.store((16-n) as u32,Relaxed);
            assert_eq!(last_slot(n),(n+count as usize-1).min(15));
        }}
        COUNT.store(1,Relaxed);ROOM.store(1,Relaxed);
    }
    #[test]
    fn address_and_ime_commands_follow_the_controller() {
        let mut i=Input::new();
        MODE.store(WEB,Relaxed);SEEN.store(ms(),Relaxed);RELEASE.store(false,Relaxed);
        FLAGS.store(0,Relaxed);
        let (tx,rx)=sync_channel(20);
        *TX.lock().unwrap()=Some(tx);
        button(&mut i,X,0);button(&mut i,0,0);
        assert_eq!(rx.try_recv().unwrap(),"padAddress");
        FLAGS.store(49,Relaxed);
        for (k,want) in [(LEFT,"keyL"),(RIGHT,"keyR"),(UP,"keyU"),(DOWN,"keyD"),(A,"accept"),(X,"padErase"),(Y,"padDone"),(B,"cancelPanel")]{
            button(&mut i,k,0);button(&mut i,0,0);
            assert_eq!(rx.try_recv().unwrap(),want);
        }
        assert!(rx.try_recv().is_err());
        button(&mut i,DOWN,0);
        assert_eq!(rx.try_recv().unwrap(),"keyD");
        i.scroll_at=0;
        button(&mut i,DOWN,0);
        assert!(rx.try_recv().is_err(),"hold leaked into page scrolling");
        i.repeat_key_at=0;
        button(&mut i,DOWN,0);
        assert_eq!(rx.try_recv().unwrap(),"keyD");
        assert!(rx.try_recv().is_err());
        FLAGS.store(0,Relaxed);
        close_app(OFF);
    }
    #[test]
    fn bounded_speeds(){
        for (m,s) in [(0,u32::MAX),(300,20),(20,300),(260,280),(100,100)] {
            DeckSpeed(m,s);
            assert_eq!(SPEED.load(Relaxed),m.clamp(20,300)+(s.clamp(20,300)<<16));
        }
        for pct in (20..=300).step_by(20) {
            for (span,extent) in [(1100.,512.),(1390.,1024.)] {
                let at=|v| mouse_target(v,span,extent,pct as f32*0.01);
                assert!(at(0.)<=0.01 && at(1.)>=extent-0.01 && at(0.5)==extent*0.5);
                for i in 0..100 {assert!(at(i as f32/100.)<at((i+1) as f32/100.));}
            }
        }
    }
}

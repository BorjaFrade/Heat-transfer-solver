//! Heat released by a source over time, in the units of that source.
use serde::Deserialize;

#[derive(Deserialize, Clone, Debug)]
#[serde(tag = "type", rename_all = "snake_case")]
pub enum Profile {
    /// Straight segments between `[time, power]` points. Two points at the
    /// same time make a jump. The end values are held outside the table.
    Table {
        points: Vec<[f64; 2]>,
        #[serde(default)]
        repeat: bool,
    },
    /// `power` during the first `on` seconds of every period, `low` otherwise.
    Pulses {
        power: f64,
        low: f64,
        period: f64,
        on: f64,
        start: f64,
    },
    /// Leaves `low` at `start` and reaches `power` half a period later.
    Sine {
        power: f64,
        low: f64,
        period: f64,
        start: f64,
    },
    /// `power` until `start`, then an exponential approach to `low`.
    Decay {
        power: f64,
        low: f64,
        period: f64,
        start: f64,
    },
}
use Profile::*;

// Times closer than this are the same instant. It exceeds the rounding of
// `start + n * period` and of the accepted steps that end there.
fn near(t: f64) -> f64 {
    1e-11 * t.abs()
}

impl Profile {
    pub fn valid(&self) -> bool {
        match self {
            Table { points, repeat } => {
                !points.is_empty()
                    && points.iter().flatten().all(|v| v.is_finite())
                    && points[0][0] >= 0.
                    && points.windows(2).all(|w| w[0][0] <= w[1][0])
                    && (!repeat || points[points.len() - 1][0] > 0.)
            }
            &Pulses {
                power,
                low,
                period,
                on,
                start,
            } => {
                [power, low, period, on, start]
                    .iter()
                    .all(|v| v.is_finite())
                    && on > 0.
                    && on < period
                    && start >= 0.
            }
            &Sine {
                power,
                low,
                period,
                start,
            }
            | &Decay {
                power,
                low,
                period,
                start,
            } => {
                [power, low, period, start].iter().all(|v| v.is_finite())
                    && period > 0.
                    && start >= 0.
            }
        }
    }

    /// Power at `t`. At a jump, `before` selects the value that ends there.
    pub fn at(&self, t: f64, before: bool) -> f64 {
        let side = if before { t - near(t) } else { t + near(t) };
        match self {
            Table { points, repeat } => {
                let cycle = if *repeat {
                    points[points.len() - 1][0]
                } else {
                    0.
                };
                let origin = if *repeat {
                    (side / cycle).floor().max(0.) * cycle
                } else {
                    0.
                };
                let next = points.partition_point(|p| origin + p[0] <= side);
                if next == 0 {
                    return points[0][1];
                }
                let [a, u] = points[next - 1];
                let Some(&[b, v]) = points.get(next) else {
                    return u;
                };
                u + (v - u) * ((t - origin - a) / (b - a)).clamp(0., 1.)
            }
            &Pulses {
                power,
                low,
                period,
                on,
                start,
            } => {
                let x = side - start;
                if x >= 0. && x - (x / period).floor() * period < on {
                    power
                } else {
                    low
                }
            }
            &Sine {
                power,
                low,
                period,
                start,
            } => {
                let x = (t - start).max(0.) / period;
                low + (power - low) * (0.5 - 0.5 * (std::f64::consts::TAU * x).cos())
            }
            &Decay {
                power,
                low,
                period,
                start,
            } => low + (power - low) * (-(t - start).max(0.) / period).exp(),
        }
    }

    /// First instant after `t` where the power jumps or changes slope.
    pub fn next(&self, t: f64) -> f64 {
        let t = t + near(t);
        match self {
            Table { points, repeat } => {
                let cycle = if *repeat {
                    points[points.len() - 1][0]
                } else {
                    0.
                };
                let origin = if *repeat {
                    (t / cycle).floor() * cycle
                } else {
                    0.
                };
                points
                    .get(points.partition_point(|p| origin + p[0] <= t))
                    .map_or(f64::INFINITY, |p| origin + p[0])
            }
            &Pulses {
                period, on, start, ..
            } => {
                if t < start {
                    return start;
                }
                let origin = start + ((t - start) / period).floor() * period;
                if t < origin + on {
                    origin + on
                } else {
                    origin + period
                }
            }
            &Sine { start, .. } | &Decay { start, .. } => {
                if t < start {
                    start
                } else {
                    f64::INFINITY
                }
            }
        }
    }

    pub fn jumps(&self, t: f64) -> bool {
        let (a, b) = (self.at(t, true), self.at(t, false));
        (a - b).abs() > 1e-9 * a.abs().max(b.abs())
    }

    /// Longest automatic step that still follows a smooth variation.
    pub fn stride(&self, t: f64) -> f64 {
        match *self {
            Sine { period, start, .. } if t + near(t) >= start => period / 20.,
            Decay { period, start, .. } if t + near(t) >= start && t < start + 20. * period => {
                period / 5.
            }
            // Resolve every ramp, even right after long steps without changes.
            Table { ref points, .. } => {
                let (end, now) = (self.next(t), self.at(t, false));
                if !end.is_finite() || self.at(end, true) == now {
                    return f64::INFINITY;
                }
                // Repeated tables come back to the same segment.
                let last = points[points.len() - 1][0];
                let local = end - ((end - near(end)) / last).floor() * last;
                points
                    .windows(2)
                    .find(|w| w[1][0] >= local - near(end) - 1e-9 * last)
                    .map_or(f64::INFINITY, |w| (w[1][0] - w[0][0]) / 5.)
            }
            _ => f64::INFINITY,
        }
    }

    /// Power of the final equilibrium. Periodic sources use their mean.
    pub fn settled(&self) -> f64 {
        match self {
            Table { points, repeat } => {
                let [end, last] = points[points.len() - 1];
                if !repeat {
                    return last;
                }
                let area: f64 = points
                    .windows(2)
                    .map(|w| (w[1][0] - w[0][0]) * (w[0][1] + w[1][1]) / 2.)
                    .sum();
                (area + points[0][0] * points[0][1]) / end
            }
            &Pulses {
                power,
                low,
                period,
                on,
                ..
            } => low + (power - low) * on / period,
            &Sine { power, low, .. } => (power + low) / 2.,
            &Decay { low, .. } => low,
        }
    }
}

/// Loads that follow a profile: row, load per unit of power and profile.
#[derive(Default, Clone)]
pub struct Drives {
    pub profiles: Vec<Profile>,
    pub loads: Vec<(usize, f64, usize)>,
}

/// Sample a profile for the editor.
#[unsafe(no_mangle)]
unsafe extern "C" fn hs_profile(
    data: *const u8,
    len: usize,
    times: *const f64,
    out: *mut f64,
    n: usize,
) -> bool {
    std::panic::catch_unwind(|| unsafe {
        let Ok(p) = serde_json::from_slice::<Profile>(std::slice::from_raw_parts(data, len)) else {
            return false;
        };
        if !p.valid() {
            return false;
        }
        for i in 0..n {
            *out.add(i) = p.at(*times.add(i), false);
        }
        true
    })
    .unwrap_or(false)
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn table_holds_ends_and_jumps() {
        let p = Table {
            points: vec![[1., 0.], [3., 10.], [3., 4.], [5., 4.]],
            repeat: false,
        };
        assert!(p.valid());
        assert_eq!(p.at(0., false), 0.);
        assert_eq!(p.at(2., false), 5.);
        assert_eq!((p.at(3., true), p.at(3., false)), (10., 4.));
        assert_eq!(p.at(9., false), 4.);
        assert_eq!((p.next(0.), p.next(1.), p.next(3.)), (1., 3., 5.));
        assert_eq!(p.next(5.), f64::INFINITY);
        assert!(p.jumps(3.) && !p.jumps(1.));
        assert_eq!(p.settled(), 4.);
    }

    #[test]
    fn repeated_table() {
        let p = Table {
            points: vec![[0., 0.], [2., 8.]],
            repeat: true,
        };
        assert!((p.at(5., false) - 4.).abs() < 1e-12);
        assert_eq!((p.at(4., true), p.at(4., false)), (8., 0.));
        assert_eq!((p.next(4.), p.settled()), (6., 4.));
    }

    #[test]
    fn ramps_take_several_steps() {
        for repeat in [false, true] {
            let p = Table {
                points: vec![[0., 1.], [10., 1.], [15., 2.], [15., 0.], [16., 0.]],
                repeat,
            };
            let origin = if repeat { 1600. } else { 0. };
            assert_eq!(p.stride(origin + 2.), f64::INFINITY);
            assert_eq!(p.stride(origin + 10.), 1.);
            assert_eq!(p.stride(origin + 14.9), 1.);
            assert_eq!(p.stride(origin + 15.), f64::INFINITY);
        }
    }

    #[test]
    fn long_pulse_trains_keep_their_edges() {
        let p = Pulses {
            power: 5.,
            low: 1.,
            period: 0.3,
            on: 0.1,
            start: 0.7,
        };
        let mut t = 0.;
        for i in 0..20001 {
            t = p.next(t);
            let expected = if i % 2 == 0 { (1., 5.) } else { (5., 1.) };
            assert_eq!((p.at(t, true), p.at(t, false)), expected);
        }
        assert!((t - 0.7 - 3000.).abs() < 1e-6);
        assert!((p.settled() - 7. / 3.).abs() < 1e-12);
    }

    #[test]
    fn invalid_profiles() {
        for json in [
            r#"{"type":"table","points":[]}"#,
            r#"{"type":"table","points":[[2,1],[1,1]]}"#,
            r#"{"type":"table","points":[[0,1]],"repeat":true}"#,
            r#"{"type":"pulses","power":1,"low":0,"period":2,"on":2,"start":0}"#,
            r#"{"type":"decay","power":1,"low":0,"period":0,"start":0}"#,
        ] {
            assert!(!serde_json::from_str::<Profile>(json).unwrap().valid());
        }
    }
}

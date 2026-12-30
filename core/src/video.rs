//! H.264 video in an MP4 file, from the pixels of the desktop.
//!
//! The encoder is pure Rust, so every release target builds with the same
//! toolchain. Constrained Baseline plays in every common player.
use rayon::prelude::*;
use rusty_h264_common::YuvPlanes;
use rusty_h264_encoder::{Encoder, EncoderConfig, Preset};
use std::fs::File;
use std::io::{BufWriter, Error, Result, Seek, SeekFrom, Write};

struct Video {
    encoder: Encoder,
    file: BufWriter<File>,
    width: usize,
    height: usize,
    fps: u32,
    planes: [Vec<u8>; 3],
    // Sequence and picture parameter sets, stored once in the file header.
    parameters: [Vec<u8>; 2],
    sizes: Vec<u32>,
    keys: Vec<u32>,
    frames: usize,
}

const START: u64 = 32;
const TICKS: u32 = 512;

impl Video {
    fn create(path: &str, width: usize, height: usize, fps: u32) -> Result<Self> {
        if width < 16 || height < 16 || width % 2 + height % 2 != 0 || fps == 0 {
            return Err(Error::other("Invalid video size"));
        }
        let mut config = EncoderConfig::baseline(width, height);
        config.preset = Preset::Fast;
        config.qp = 20;
        config.gop_size = fps;
        config.framerate = fps as f32;
        let encoder = Encoder::new(config).map_err(|e| Error::other(e.to_string()))?;
        let mut file = BufWriter::new(File::create(path)?);
        file.write_all(&boxed(
            b"ftyp",
            &[b"isom\0\0\x02\0isomiso2avc1mp41".as_slice()],
        ))?;
        // Samples follow in one block whose 64-bit size is known at the end.
        file.write_all(&1u32.to_be_bytes())?;
        file.write_all(b"mdat")?;
        file.write_all(&[0; 8])?;
        Ok(Self {
            encoder,
            file,
            width,
            height,
            fps,
            planes: [
                vec![0; width * height],
                vec![0; width * height / 4],
                vec![0; width * height / 4],
            ],
            parameters: Default::default(),
            sizes: vec![],
            keys: vec![],
            frames: 0,
        })
    }

    /// `red` is the position of the red byte in each 4-byte pixel.
    fn add(&mut self, pixels: &[u8], red: usize) -> Result<()> {
        let w = self.width;
        if pixels.len() != 4 * w * self.height || !matches!(red, 0 | 2) {
            return Err(Error::other("Invalid video frame"));
        }
        // BT.709 with limited range, which the file declares.
        let rgb = |p: &[u8]| [p[red] as f32, p[1] as f32, p[2 - red] as f32];
        let [luma, cb, cr] = &mut self.planes;
        luma.par_chunks_mut(2 * w)
            .zip(cb.par_chunks_mut(w / 2))
            .zip(cr.par_chunks_mut(w / 2))
            .zip(pixels.par_chunks(8 * w))
            .for_each(|(((y, u), v), rows)| {
                for (y, p) in y.iter_mut().zip(rows.as_chunks::<4>().0) {
                    let [r, g, b] = rgb(p);
                    *y = (16.5 + 0.182586 * r + 0.614231 * g + 0.062007 * b) as u8;
                }
                for x in 0..w / 2 {
                    let mut c = [0.; 3];
                    for i in [2 * x, 2 * x + 1, w + 2 * x, w + 2 * x + 1] {
                        let p = rgb(&rows[4 * i..4 * i + 4]);
                        for (c, p) in c.iter_mut().zip(p) {
                            *c += p / 4.;
                        }
                    }
                    let [r, g, b] = c;
                    u[x] = (128.5 - 0.100644 * r - 0.338572 * g + 0.439216 * b) as u8;
                    v[x] = (128.5 + 0.439216 * r - 0.398942 * g - 0.040274 * b) as u8;
                }
            });
        let picture = YuvPlanes {
            width: w,
            height: self.height,
            y: &self.planes[0],
            u: &self.planes[1],
            v: &self.planes[2],
            stride_y: w,
            stride_c: w / 2,
        };
        let unit = self
            .encoder
            .encode_planes(&picture)
            .map_err(|e| Error::other(e.to_string()))?;
        self.frames += 1;
        self.store(&unit)
    }

    // MP4 replaces the start codes of the encoder with lengths.
    fn store(&mut self, unit: &[u8]) -> Result<()> {
        let mut size = 0;
        let mut key = false;
        for nal in split(unit) {
            match nal[0] & 31 {
                7 => self.parameters[0] = nal.to_vec(),
                8 => self.parameters[1] = nal.to_vec(),
                9 => {}
                kind => {
                    key |= kind == 5;
                    self.file.write_all(&(nal.len() as u32).to_be_bytes())?;
                    self.file.write_all(nal)?;
                    size += 4 + nal.len() as u32;
                }
            }
        }
        if size > 0 {
            self.sizes.push(size);
            if key {
                self.keys.push(self.sizes.len() as u32);
            }
        }
        Ok(())
    }

    fn finish(mut self) -> Result<()> {
        // One stored picture per frame, or times in the video would shift.
        if self.frames == 0
            || self.sizes.len() != self.frames
            || self.parameters.iter().any(|p| p.len() < 4)
        {
            return Err(Error::other("The video is incomplete"));
        }
        let header = self.header();
        self.file.write_all(&header)?;
        let data: u64 = self.sizes.iter().map(|&s| s as u64).sum();
        self.file.seek(SeekFrom::Start(START + 8))?;
        self.file.write_all(&(16 + data).to_be_bytes())?;
        self.file.flush()
    }

    fn header(&self) -> Vec<u8> {
        let be =
            |values: &[u32]| -> Vec<u8> { values.iter().flat_map(|v| v.to_be_bytes()).collect() };
        let n = self.sizes.len() as u32;
        let (scale, length) = (self.fps * TICKS, n * TICKS);
        let (w, h) = (self.width as u32, self.height as u32);
        let matrix = be(&[0x10000, 0, 0, 0, 0x10000, 0, 0, 0, 0x4000_0000]);
        let [sps, pps] = &self.parameters;
        let config = boxed(
            b"avcC",
            &[
                &[1, sps[1], sps[2], sps[3], 0xff, 0xe1],
                &(sps.len() as u16).to_be_bytes(),
                sps,
                &[1],
                &(pps.len() as u16).to_be_bytes(),
                pps,
            ],
        );
        let color = boxed(b"colr", &[b"nclx\0\x01\0\x01\0\x01\0"]);
        let entry = boxed(
            b"avc1",
            &[
                &[0, 0, 0, 0, 0, 0, 0, 1],
                &[0; 16],
                &be(&[w << 16 | h, 0x48_0000, 0x48_0000, 0, 1 << 16]),
                &[0; 30],
                &[0, 24, 0xff, 0xff],
                &config,
                &color,
            ],
        );
        let table = boxed(
            b"stbl",
            &[
                &boxed(b"stsd", &[&be(&[0, 1]), &entry]),
                &boxed(b"stts", &[&be(&[0, 1, n, TICKS])]),
                &boxed(
                    b"stss",
                    &[&be(&[0, self.keys.len() as u32]), &be(&self.keys)],
                ),
                &boxed(b"stsc", &[&be(&[0, 1, 1, n, 1])]),
                &boxed(b"stsz", &[&be(&[0, 0, n]), &be(&self.sizes)]),
                &boxed(b"stco", &[&be(&[0, 1, START as u32 + 16])]),
            ],
        );
        let media = boxed(
            b"minf",
            &[
                &boxed(b"vmhd", &[&be(&[1, 0, 0])]),
                &boxed(
                    b"dinf",
                    &[&boxed(
                        b"dref",
                        &[&be(&[0, 1]), &boxed(b"url ", &[&be(&[1])])],
                    )],
                ),
                &table,
            ],
        );
        let track = boxed(
            b"trak",
            &[
                &boxed(
                    b"tkhd",
                    &[
                        &be(&[3, 0, 0, 1, 0, length, 0, 0, 0, 0]),
                        &matrix,
                        &be(&[w << 16, h << 16]),
                    ],
                ),
                &boxed(
                    b"mdia",
                    &[
                        &boxed(b"mdhd", &[&be(&[0, 0, 0, scale, length, 0x55c4_0000])]),
                        &boxed(b"hdlr", &[&be(&[0, 0]), b"vide", &[0; 12], b"HeatSim\0"]),
                        &media,
                    ],
                ),
            ],
        );
        let movie = boxed(
            b"mvhd",
            &[
                &be(&[0, 0, 0, scale, length, 0x10000, 0x100_0000, 0, 0]),
                &matrix,
                &[0; 24],
                &be(&[2]),
            ],
        );
        boxed(b"moov", &[&movie, &track])
    }
}

fn boxed(name: &[u8; 4], parts: &[&[u8]]) -> Vec<u8> {
    let body = parts.concat();
    let mut out = (body.len() as u32 + 8).to_be_bytes().to_vec();
    out.extend_from_slice(name);
    out.extend(body);
    out
}

/// Units of an Annex B stream without their start codes.
fn split(stream: &[u8]) -> Vec<&[u8]> {
    let starts: Vec<_> = (2..stream.len())
        .filter(|&i| stream[i - 2..=i] == [0, 0, 1])
        .map(|i| i + 1)
        .collect();
    starts
        .iter()
        .enumerate()
        .map(|(j, &a)| {
            let mut b = starts.get(j + 1).map_or(stream.len(), |&next| next - 3);
            while b > a && stream[b - 1] == 0 {
                b -= 1;
            }
            &stream[a..b]
        })
        .filter(|nal| !nal.is_empty())
        .collect()
}

/// Null on failure. Dropping the handle without finishing leaves a partial file.
#[unsafe(no_mangle)]
unsafe extern "C" fn hs_video_open(
    path: *const u8,
    len: usize,
    width: usize,
    height: usize,
    fps: u32,
) -> *mut std::ffi::c_void {
    std::panic::catch_unwind(|| {
        let path = std::str::from_utf8(unsafe { std::slice::from_raw_parts(path, len) }).ok()?;
        let video = Video::create(path, width, height, fps).ok()?;
        Some(Box::into_raw(Box::new(video)).cast())
    })
    .ok()
    .flatten()
    .unwrap_or(std::ptr::null_mut())
}

#[unsafe(no_mangle)]
unsafe extern "C" fn hs_video_add(
    video: *mut std::ffi::c_void,
    pixels: *const u8,
    len: usize,
    red: usize,
) -> bool {
    std::panic::catch_unwind(|| unsafe {
        let video = &mut *video.cast::<Video>();
        video
            .add(std::slice::from_raw_parts(pixels, len), red)
            .is_ok()
    })
    .unwrap_or(false)
}

/// Releases the handle. `keep` also completes the file.
#[unsafe(no_mangle)]
unsafe extern "C" fn hs_video_close(video: *mut std::ffi::c_void, keep: bool) -> bool {
    std::panic::catch_unwind(|| {
        let video = unsafe { Box::from_raw(video.cast::<Video>()) };
        !keep || video.finish().is_ok()
    })
    .unwrap_or(false)
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn annex_b_units() {
        let stream = [0, 0, 0, 1, 7, 9, 0, 0, 1, 8, 5, 0, 0, 0, 1, 5, 0, 3];
        assert_eq!(split(&stream), [&[7u8, 9][..], &[8, 5], &[5, 0, 3]]);
        assert!(split(&[1, 2]).is_empty());
    }

    #[test]
    fn boxes_describe_every_frame() {
        let path = std::env::temp_dir().join(format!("heatsim-{}.mp4", std::process::id()));
        let name = path.to_str().unwrap();
        assert!(Video::create(name, 33, 32, 30).is_err());
        let (w, h) = (98, 50);
        let mut video = Video::create(name, w, h, 10).unwrap();
        assert!(video.add(&[0; 4], 2).is_err());
        for k in 0..25 {
            let pixels: Vec<u8> = (0..w * h)
                .flat_map(|i| [(i % w + 4 * k) as u8, 80, (i / w * 5) as u8, 255])
                .collect();
            video.add(&pixels, 2).unwrap();
        }
        assert_eq!(video.keys, [1, 11, 21]);
        video.finish().unwrap();
        let data = std::fs::read(&path).unwrap();
        std::fs::remove_file(&path).unwrap();
        // Walk the top level: the sizes must add up to the file.
        let word = |i: usize| u32::from_be_bytes(data[i..i + 4].try_into().unwrap()) as usize;
        assert_eq!((word(0), word(32)), (START as usize, 1));
        let block = u64::from_be_bytes(data[40..48].try_into().unwrap()) as usize;
        assert_eq!(&data[32 + block + 4..32 + block + 8], b"moov");
        assert_eq!(32 + block + word(32 + block), data.len());
        // The first sample starts where the table says, with a valid length.
        assert!(word(48) < block);
    }
}

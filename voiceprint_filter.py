#!/usr/bin/env python
# 声纹门控：只保留与参考声纹相似的声音段。
# 用法: voiceprint_filter.py <参考声纹.wav> <输入.wav> <输出.wav>
# 全部依赖和模型都在本目录下（models/），不依赖固定盘符。

import os
import sys
import wave

import numpy as np
import sherpa_onnx

MODEL = os.path.join(os.path.dirname(os.path.abspath(__file__)), "models", "eres2netv2.onnx")
SAMPLE_RATE = 16000
WIN_SEC = 1.5       # 每个判断窗口
HOP_SEC = 0.5       # 窗口步进
THRESHOLD = 0.62    # 余弦相似度阈值：>= 认为是你
OTHER_GAIN = 0.05   # 别人的声音衰减到 5%（不是全 0，避免生硬）


def read_wav(path):
    with wave.open(path, "rb") as w:
        n = w.getnframes()
        data = w.readframes(n)
        rate = w.getframerate()
        ch = w.getnchannels()
        sw = w.getsampwidth()
    if sw != 2:
        raise ValueError("需要 16-bit WAV")
    x = np.frombuffer(data, dtype=np.int16).astype(np.float32) / 32768.0
    if ch > 1:
        x = x.reshape(-1, ch).mean(axis=1)
    if rate != SAMPLE_RATE:
        new_len = int(len(x) * SAMPLE_RATE / rate)
        x = np.interp(
            np.linspace(0, len(x), new_len, endpoint=False),
            np.arange(len(x)),
            x,
        ).astype(np.float32)
    return x, rate


def write_wav(path, x):
    """x 是 16kHz 分析域数据，统一重采样回 48kHz 再写：DeepFilterNet 收到 16k 输入会输出全静音。"""
    new_len = int(len(x) * 48000 / SAMPLE_RATE)
    x = np.interp(
        np.linspace(0, len(x), new_len, endpoint=False),
        np.arange(len(x)),
        x,
    ).astype(np.float32)
    with wave.open(path, "wb") as w:
        w.setnchannels(1)
        w.setsampwidth(2)
        w.setframerate(48000)
        w.writeframes((np.clip(x, -1, 1) * 32767).astype(np.int16).tobytes())


def embed_multi(extractor, x):
    """参考声纹：切成多个窗口分别取 embedding 再平均，比单窗口稳。"""
    win = int(WIN_SEC * SAMPLE_RATE)
    embs = []
    for start in range(0, max(1, len(x) - win + 1), win // 2):
        seg = x[start:start + win]
        if len(seg) < win // 2:
            break
        e = embed(extractor, seg)
        if e is not None:
            embs.append(e)
    if not embs:
        return None
    m = np.mean(embs, axis=0)
    return m / (np.linalg.norm(m) + 1e-8)


def embed(extractor, x):
    s = extractor.create_stream()
    s.accept_waveform(SAMPLE_RATE, x)
    s.input_finished()
    if not extractor.is_ready(s):
        return None
    return np.array(extractor.compute(s), dtype=np.float32)


def main():
    if len(sys.argv) < 4:
        print("usage: voiceprint_filter.py <ref.wav> <in.wav> <out.wav>", file=sys.stderr)
        return 1

    ref_path, in_path, out_path = sys.argv[1], sys.argv[2], sys.argv[3]

    cfg = sherpa_onnx.SpeakerEmbeddingExtractorConfig(
        model=MODEL, num_threads=2, debug=False
    )
    ex = sherpa_onnx.SpeakerEmbeddingExtractor(cfg)

    ref, _ = read_wav(ref_path)
    ref_emb = embed_multi(ex, ref)
    if ref_emb is None:
        print("ref embedding failed", file=sys.stderr)
        return 2

    x, _ = read_wav(in_path)
    n = len(x)
    win = int(WIN_SEC * SAMPLE_RATE)
    hop = int(HOP_SEC * SAMPLE_RATE)

    frames = []
    for start in range(0, max(1, n - win + 1), hop):
        seg = x[start:start + win]
        if len(seg) < win // 2:
            break
        emb = embed(ex, seg)
        if emb is None:
            frames.append((start, win, 0.0))
            continue
        emb = emb / (np.linalg.norm(emb) + 1e-8)
        frames.append((start, win, float(np.dot(ref_emb, emb))))

    if not frames:
        print("no frames", file=sys.stderr)
        return 3

    kept = sum(1 for _, _, s in frames if s >= THRESHOLD)

    # 保护：几乎没匹配上说明声纹不对/没有你说话，原样输出，别把整段变哑
    if kept < 3 or kept < len(frames) * 0.05:
        write_wav(out_path, x)
        print("fallback: too few matches (%d/%d), keep original" % (kept, len(frames)))
        return 0

    # 按窗口中心独立决策：每个窗口只管自己中心那一小段，
    # 避免 3 秒窗口重叠时高相似段"覆盖"旁边低相似段（舍友声音漏进来）
    mask = np.zeros(n, dtype=np.float32)
    hop = int(HOP_SEC * SAMPLE_RATE)
    for start, wl, sim in frames:
        center = start + wl // 2
        gain = 1.0 if sim >= THRESHOLD else OTHER_GAIN
        seg_start = max(0, center - hop // 2)
        seg_end = min(n, center + hop // 2)
        mask[seg_start:seg_end] = gain

    # 平滑，避免突变
    k = 1600
    kernel = np.ones(k, dtype=np.float32) / k
    mask = np.convolve(mask, kernel, mode="same")

    y = x * mask
    peak = float(np.max(np.abs(y))) + 1e-8
    if peak > 0.95:
        y = y * (0.95 / peak)

    write_wav(out_path, y)

    print("ok: %d frames, %d kept (%.0f%%)" % (len(frames), kept, 100.0 * kept / len(frames)))
    return 0


if __name__ == "__main__":
    sys.exit(main())
"""Recompute the bounded, own-WARP evidence without calling the C# collector or reading private fields."""
import json
import math
import sys
from pathlib import Path


def close(got, expected):
    if expected is None:
        assert got is None, (got, expected)
    else:
        assert type(got) in (int, float) and math.isfinite(got) and math.isclose(got, expected, rel_tol=1e-8, abs_tol=1e-8), (got, expected)


def audit(receipt_path, intervals_path):
    receipt = json.loads(Path(receipt_path).read_text(encoding="utf-8-sig"))
    raw = json.loads(Path(intervals_path).read_text(encoding="utf-8-sig"))
    assert raw["schema"] in (1, 2, 3) and set(raw) == ({"schema", "frequency", "accepted", "online"} if raw["schema"] >= 2 else {"schema", "frequency", "accepted"})
    assert receipt["passed"] and receipt["positive"] == "measured-window"
    freq, rows, summary = raw["frequency"], raw["accepted"], receipt["summary"]
    assert type(freq) is int and 0 < freq <= 10**12
    assert 2 <= len(rows) == summary["Frames"] <= 65536
    trend = []
    ms, prev_q, prev_group = [], -1, -1
    block_ms, block_n, first_q = 0., 0, None
    for row in rows:
        assert set(row) == ({"RelativeStartQpc", "RelativeQpc", "PresentMs", "Run"} if raw["schema"]==3 else {"RelativeQpc", "PresentMs", "Run"})
        current, frame, group = row["RelativeQpc"], row["PresentMs"], row["Run"]
        assert type(current) is int and current > prev_q and 0 <= current <= freq * 60
        assert type(group) is int and group >= max(0, prev_group)
        assert type(frame) in (int, float) and math.isfinite(frame) and frame > 0
        if group != prev_group:
            block_ms,block_n = 0.,0
        elif abs((current - prev_q) * 1000 / freq - frame) > 0.25000001:
            raise ValueError("unaccounted frame interval inside contiguous run")
        ms.append(frame)
        if raw["schema"] == 3:
            begin = row["RelativeStartQpc"]
            assert type(begin) is int and 0 <= begin < current and (group!=prev_group or begin==prev_q)
            assert abs((current-begin)*1000/freq-frame) <= .25000001
            if block_n == 0: first_q = begin
        block_ms += frame; block_n += 1
        if block_ms >= 1000:
            # Historical receipts v1/v2 keep their former unbounded upper interval; never reinterpret an archive.
            if raw["schema"] != 3 or (block_ms <= 1250 and .95 <= (current-first_q)/freq <= 1.25):
                dt = block_ms/block_n
                trend.append((current/freq, 1000/dt, dt))
            block_ms,block_n = 0.,0
        prev_q, prev_group = current, group
    close(summary["AverageFps"], 1000 * len(ms) / math.fsum(ms))
    close(summary["CoveredSeconds"], math.fsum(ms) / 1000)
    for field, gate, divisor in [("Low1Fps", 300, 100), ("Low01Fps", 5000, 1000)]:
        n = math.ceil(len(ms)/divisor)
        tail = sorted(ms, reverse=True)[:n]
        close(summary[field], 1000*n/math.fsum(tail) if len(ms)>=gate else None)
    close(summary["PeakWindowFps"], max((x[1] for x in trend), default=None))
    assert len(summary["Trend"]) == len(trend)
    for point, calculated in zip(summary["Trend"], trend):
        for key, value in zip(("SecondsFromStart", "Fps", "MeanFrameMs"), calculated):
            close(point[key], value)
    if raw["schema"] >= 2:
        assert 3 <= len(raw["online"]) == receipt["distinct_online_qpc_windows"] <= 60
        previous_end = -1
        for observed in raw["online"]:
            assert set(observed) == {"start", "end", "count", "fps", "mean", "age_s"}
            start, end = observed["start"], observed["end"]
            assert type(start) is int and type(end) is int and 0 <= start < end and start >= previous_end
            assert 0 <= observed["age_s"] < 2.10
            section = [r for r in rows if start < r["RelativeQpc"] <= end]
            assert len(section) == observed["count"] and section[-1]["RelativeQpc"] == end
            assert len({r["Run"] for r in section}) == 1
            assert abs((section[0]["RelativeQpc"]-start)*1000/freq-section[0]["PresentMs"]) <= .25000001
            total = math.fsum(r["PresentMs"] for r in section)
            assert total >= 999.99999
            if raw["schema"]==3: assert total <= 1250.00001 and .95 <= (end-start)/freq <= 1.25
            close(observed["fps"], 1000*len(section)/total)
            close(observed["mean"], total/len(section))
            previous_end = end
        print(f"ONLINE_WINDOWS_MATCH: {len(raw['online'])} distinct, fresh, actual live callbacks independently reconciled against accepted source intervals")
    print(f"OWNED_WARP_RECEIPT_MATCH: {len(ms)} intervals, {len(trend)} windows; mean/peak/coverage/1%/0.1% independently recomputed")


if __name__ == "__main__":
    audit(*sys.argv[1:])

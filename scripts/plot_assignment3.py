#!/usr/bin/env python3
"""Plot the figures for ASSIGNMENT_3.md from the evidence collected by Run-Assignment3.ps1.

Input : evidence/a3/<scenario>-<timestamp>/{messages.csv, depth.csv, sensor.csv, scenario.json}
        (if a scenario has been run more than once, the newest run is used)
Output: docs/a3/fig1_queue_depth.png, fig2_processing_lag.png,
        fig3_queue_vs_sensor_buffer.png, fig4_age_vs_lag.png and a3-summary.csv

Usage (from the repository root):
    python scripts/plot_assignment3.py
    python scripts/plot_assignment3.py --evidence evidence/a3 --out docs/a3
"""
from __future__ import annotations

import argparse
import json
import sys
from pathlib import Path

import matplotlib

matplotlib.use("Agg")  # render to files, no window needed
import matplotlib.pyplot as plt
import numpy as np
import pandas as pd
from matplotlib.patches import Patch

REPO_ROOT = Path(__file__).resolve().parents[1]

# Palette: blue = queue / processing lag, orange = sensor buffer. Text uses neutral inks.
SURFACE, INK, INK2, GRID = "#ffffff", "#191919", "#666666", "#e6e6e6"
BLUE, ORANGE = "#257de0", "#f47230"

plt.rcParams.update({
    "font.family": "DejaVu Sans", "font.size": 10,
    "axes.edgecolor": GRID, "axes.labelcolor": INK2, "axes.titlecolor": INK,
    "xtick.color": INK2, "ytick.color": INK2, "text.color": INK,
    "figure.facecolor": SURFACE, "axes.facecolor": SURFACE,
    "axes.spines.top": False, "axes.spines.right": False,
    "axes.grid": True, "grid.color": GRID, "grid.linewidth": 0.8,
    "axes.axisbelow": True,
})

NAMES = {
    "normal": "1  Normal operation",
    "burst": "2  Reconnection burst",
    "sustained": "3  Sustained overload",
    "backpressure": "4  Reconnection + backpressure",
    "sustained-bp": "Extra: sustained overload + backpressure",
}
REQUIRED = ["normal", "burst", "sustained", "backpressure"]


def find_run(evidence: Path, scenario: str) -> Path:
    """Newest run folder for a scenario. The timestamp in the name sorts chronologically."""
    runs = sorted(p for p in evidence.glob(f"{scenario}-2*") if p.is_dir())
    if not runs:
        raise FileNotFoundError(f"No run folder '{scenario}-<timestamp>' found in {evidence}")
    return runs[-1]


def load(evidence: Path, scenario: str) -> dict:
    run = find_run(evidence, scenario)
    messages = pd.read_csv(run / "messages.csv")
    depth = pd.read_csv(run / "depth.csv")
    sensor = pd.read_csv(run / "sensor.csv")
    # PowerShell writes JSON with a byte order mark, so read it as utf-8-sig.
    cfg = json.loads((run / "scenario.json").read_text(encoding="utf-8-sig"))["parameters"]

    t0 = sensor.loc[sensor.event == "START", "timestampMs"].iloc[0]
    messages = messages.sort_values("publishedAtMs").reset_index(drop=True)
    messages["t_pub"] = (messages.publishedAtMs - t0) / 1000
    messages["lag_s"] = messages.processingLagMs / 1000
    messages["age_s"] = messages.ageMs / 1000
    messages["buffer_s"] = (messages.publishedAtMs - messages.recordedAtMs) / 1000
    depth["t"] = (depth.timestampMs - t0) / 1000
    sensor["t"] = (sensor.timestampMs - t0) / 1000
    return {"run": run.name, "cfg": cfg, "m": messages, "dp": depth, "s": sensor, "t0": t0}


def reconnect_t(d: dict) -> float | None:
    e = d["s"][d["s"].event == "RECONNECTED"]
    return float(e.t.iloc[0]) if len(e) else None


def title(ax, scenario: str) -> None:
    ax.set_title(NAMES[scenario], loc="left", fontsize=11, fontweight="bold", color=INK, pad=14)


def finish(fig, out: Path, name: str, note: str) -> None:
    fig.text(0.01, 0.005, note, fontsize=8, color=INK2, ha="left", va="bottom")
    fig.savefig(out / name, dpi=160, facecolor=SURFACE)
    plt.close(fig)
    print(f"wrote {out / name}")


def fig1_queue_depth(D: dict, out: Path) -> None:
    fig, axs = plt.subplots(2, 2, figsize=(11, 7), sharex=True, sharey=True)
    for ax, scn in zip(axs.flat, REQUIRED):
        d = D[scn]
        dp = d["dp"]
        ax.plot(dp.t, dp.queueDepth, color=BLUE, lw=2, solid_capstyle="round")
        rt = reconnect_t(d)
        if rt is not None:
            ax.axvline(rt, color=INK2, lw=1, ls=(0, (4, 3)))
            ax.text(rt - 0.4, 300, "reconnect", fontsize=8.5, color=INK2, ha="right", va="top")
        capacity = d["cfg"]["Capacity"]
        if capacity:
            ax.axhline(capacity, color=INK2, lw=1, ls=(0, (4, 3)))
            ax.text(39.5, capacity + 6, f"capacity = {capacity}", fontsize=8.5, color=INK2, ha="right")
        pk = dp.loc[dp.queueDepth.idxmax()]
        ax.plot([pk.t], [pk.queueDepth], "o", ms=7, color=BLUE, mec=SURFACE, mew=2)
        ax.annotate(f"peak {int(pk.queueDepth)}", (pk.t, pk.queueDepth),
                    xytext=(8, 4 if pk.queueDepth > 5 else 10), textcoords="offset points", fontsize=9, color=INK)
        title(ax, scn)
        ax.set_xlim(0, 40)
        ax.set_ylim(0, 320)
    for ax in axs[1]:
        ax.set_xlabel("seconds since sensor start")
    for ax in axs[:, 0]:
        ax.set_ylabel("messages waiting in queue")
    fig.suptitle("Queue depth in RabbitMQ: bounded by backpressure, otherwise limited only by the burst or overload size",
                 x=0.01, ha="left", fontsize=12, fontweight="bold")
    fig.tight_layout(rect=(0, 0.03, 1, 0.95))
    delay = D["burst"]["cfg"].get("DelayMs", "?")
    finish(fig, out, "fig1_queue_depth.png",
           f"Consumer processing delay {delay} ms (about 16 messages/s measured). "
           "Queue depth sampled every 250 ms (messages_ready).")


def fig2_processing_lag(D: dict, out: Path) -> None:
    fig, axs = plt.subplots(2, 2, figsize=(11, 7), sharex=True, sharey=True)
    for ax, scn in zip(axs.flat, REQUIRED):
        d = D[scn]
        m = d["m"]
        ax.plot(m.t_pub, m.lag_s, color=BLUE, lw=1.8, solid_capstyle="round")
        rt = reconnect_t(d)
        if rt is not None:
            ax.axvline(rt, color=INK2, lw=1, ls=(0, (4, 3)))
            ax.text(rt - 0.4, 19.5, "reconnect", fontsize=8.5, color=INK2, ha="right", va="top")
        i = m.lag_s.idxmax()
        ax.plot([m.t_pub[i]], [m.lag_s[i]], "o", ms=7, color=BLUE, mec=SURFACE, mew=2)
        if m.t_pub[i] < 3:  # peak at the left edge: label to the right of it
            ax.annotate(f"max {m.lag_s[i]:.2f} s", (m.t_pub[i], m.lag_s[i]), xytext=(10, 12),
                        textcoords="offset points", fontsize=9, color=INK, ha="left")
        elif m.lag_s[i] > 15:  # peak at the end of a rising line: label to the right
            ax.annotate(f"max {m.lag_s[i]:.1f} s", (m.t_pub[i], m.lag_s[i]), xytext=(10, -3),
                        textcoords="offset points", fontsize=9, color=INK, ha="left")
        else:
            ax.annotate(f"max {m.lag_s[i]:.1f} s", (m.t_pub[i], m.lag_s[i]), xytext=(-8, 8),
                        textcoords="offset points", fontsize=9, color=INK, ha="right")
        ax.text(0.02, 0.90, f"mean {m.lag_s.mean():.2f} s\np95 {m.lag_s.quantile(.95):.2f} s",
                transform=ax.transAxes, fontsize=9, color=INK2, ha="left", va="top", linespacing=1.4)
        title(ax, scn)
        ax.set_xlim(0, 40)
        ax.set_ylim(0, 20)
    for ax in axs[1]:
        ax.set_xlabel("seconds since sensor start (time of publication)")
    for ax in axs[:, 0]:
        ax.set_ylabel("processing lag (s)")
    fig.suptitle("Processing lag = completed processing minus publication time",
                 x=0.01, ha="left", fontsize=12, fontweight="bold")
    fig.tight_layout(rect=(0, 0.03, 1, 0.95))
    finish(fig, out, "fig2_processing_lag.png",
           "One point per message (300-600 per scenario). Lag excludes the time a reading waited in the sensor buffer; see figure 4.")


def fig3_queue_vs_sensor_buffer(D: dict, out: Path) -> None:
    fig, axs = plt.subplots(2, 2, figsize=(11, 7), sharex=True, sharey=True)
    for ax, scn in zip(axs.flat, ["burst", "backpressure", "sustained", "sustained-bp"]):
        d = D[scn]
        dp = d["dp"]
        sm = d["s"][d["s"].event == "SAMPLE"]
        ax.plot(dp.t, dp.queueDepth, color=BLUE, lw=2, solid_capstyle="round")
        ax.plot(sm.t, sm.pending, color=ORANGE, lw=2, solid_capstyle="round")
        kb, ks = dp.queueDepth.idxmax(), sm.pending.idxmax()
        qx, qy = dp.t[kb], dp.queueDepth[kb]
        sx, sy = sm.t[ks], sm.pending[ks]
        ax.text(qx + 0.6, qy + (8 if qy > 25 else 10), f"RabbitMQ queue (peak {int(qy)})", color=INK, fontsize=9, ha="left")
        if abs(qx - sx) < 3:  # peaks almost coincide: put the sensor label to the left of its peak
            ax.text(sx - 0.6, sy + 8, f"sensor buffer (peak {int(sy)})", color=INK, fontsize=9, ha="right")
        else:
            ax.text(sx + 0.6, sy + 8, f"sensor buffer (peak {int(sy)})", color=INK, fontsize=9, ha="left")
        ax.plot([qx], [qy], "o", ms=6, color=BLUE, mec=SURFACE, mew=2)
        ax.plot([sx], [sy], "o", ms=6, color=ORANGE, mec=SURFACE, mew=2)
        title(ax, scn)
        ax.set_xlim(0, 40)
        ax.set_ylim(0, 340)
    for ax in axs[1]:
        ax.set_xlabel("seconds since sensor start")
    for ax in axs[:, 0]:
        ax.set_ylabel("messages waiting")
    fig.suptitle("Backpressure does not remove the backlog, it moves it from the queue into the sensor buffer",
                 x=0.01, ha="left", fontsize=12, fontweight="bold")
    fig.tight_layout(rect=(0, 0.03, 1, 0.95))
    finish(fig, out, "fig3_queue_vs_sensor_buffer.png",
           "Blue: messages_ready in RabbitMQ. Orange: readings waiting in the sensor's in-memory buffer. Both sampled every 250 ms.")


def fig4_age_vs_lag(D: dict, out: Path) -> None:
    fig, axs = plt.subplots(1, 2, figsize=(11, 4.8), sharey=True)
    for ax, scn in zip(axs, ["burst", "backpressure"]):
        m = D[scn]["m"]
        x = np.arange(len(m))
        ax.fill_between(x, 0, m.buffer_s, color=ORANGE, lw=0)
        ax.fill_between(x, m.buffer_s, m.buffer_s + m.lag_s, color=BLUE, lw=0)
        ax.plot(x, m.buffer_s, color=SURFACE, lw=1.2)  # thin gap between the two fills
        ax.plot(x, m.age_s, color=INK, lw=0.8)
        ax.set_xlim(0, len(m) - 1)
        ax.set_ylim(0, 22)
        title(ax, scn)
        ax.set_xlabel("message number (publication order)")
        i = m.age_s.idxmax()
        ax.annotate(f"oldest reading: {m.age_s[i]:.1f} s old", (i, m.age_s[i]), xytext=(40, -4),
                    textcoords="offset points", fontsize=9, color=INK)
        ax.legend(handles=[Patch(color=ORANGE, label="time in sensor buffer"),
                           Patch(color=BLUE, label="processing lag"),
                           plt.Line2D([0], [0], color=INK, lw=1, label="total age (ageMs)")],
                  loc="upper right", frameon=False, fontsize=9, labelcolor=INK)
    axs[0].set_ylabel("age of the reading when processed (s)")
    fig.suptitle("Total delay since the temperature was recorded = sensor-buffer time + processing lag",
                 x=0.01, ha="left", fontsize=12, fontweight="bold")
    fig.tight_layout(rect=(0, 0.04, 1, 0.93))
    finish(fig, out, "fig4_age_vs_lag.png",
           "Black line = ageMs = completedAt - recordedAt. Backpressure shrinks the blue band but the total age is almost unchanged.")


def summary(D: dict, out: Path) -> None:
    rows = []
    for scn, d in D.items():
        m, dp, s, cfg, t0 = d["m"], d["dp"], d["s"], d["cfg"], d["t0"]
        gen_end = (m.recordedAtMs.max() - t0) / 1000
        rt = reconnect_t(d)
        ref = rt if rt is not None else gen_end  # reconnect, or end of generation if there was no outage
        after = dp[dp.t >= ref]
        busy = after[after.queueDepth > 1]
        rec_end = busy.t.max() if len(busy) else ref
        nxt = after[after.t > rec_end]
        rec_end = nxt.t.iloc[0] if len(nxt) else rec_end
        comp_end = (m.completedAtMs.max() - t0) / 1000
        pub = m.publishedAtMs.sort_values().values
        rows.append({
            "scenario": scn, "run": d["run"], "messages": len(m), "unique_ids": m.readingId.nunique(),
            "outage_s": cfg["OutageMs"] / 1000, "capacity": cfg["Capacity"],
            "arrival_rate_per_s": round(len(pub) / ((pub[-1] - pub[0]) / 1000), 1),
            "service_rate_per_s": round((len(m) - 1) / ((m.completedAtMs.max() - m.completedAtMs.min()) / 1000), 1),
            "depth_max": int(dp.queueDepth.max()),
            "sensor_buffer_max": int(s[s.event == "SAMPLE"].pending.max()),
            "throttled_429": int(s.throttledTotal.max()),
            "lag_mean_s": round(m.lag_s.mean(), 2), "lag_p95_s": round(m.lag_s.quantile(.95), 2),
            "lag_max_s": round(m.lag_s.max(), 2),
            "age_mean_s": round(m.age_s.mean(), 2), "age_max_s": round(m.age_s.max(), 2),
            "recovery_ref": "reconnect" if rt is not None else "end of generation",
            "recovery_s": round(rec_end - ref, 1),
            "total_run_s": round(comp_end, 1),
        })
    table = pd.DataFrame(rows)
    table.to_csv(out / "a3-summary.csv", index=False)
    print(f"wrote {out / 'a3-summary.csv'}")
    print(table.drop(columns=["run"]).to_string(index=False))


def main() -> int:
    parser = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    parser.add_argument("--evidence", type=Path, default=REPO_ROOT / "evidence" / "a3",
                        help="folder with the scenario run folders (default: evidence/a3)")
    parser.add_argument("--out", type=Path, default=REPO_ROOT / "docs" / "a3",
                        help="folder for the figures (default: docs/a3, created if missing)")
    args = parser.parse_args()

    try:
        D = {scn: load(args.evidence, scn) for scn in NAMES}
    except (FileNotFoundError, KeyError, IndexError) as exc:
        print(f"error: {exc}", file=sys.stderr)
        return 1

    args.out.mkdir(parents=True, exist_ok=True)
    fig1_queue_depth(D, args.out)
    fig2_processing_lag(D, args.out)
    fig3_queue_vs_sensor_buffer(D, args.out)
    fig4_age_vs_lag(D, args.out)
    summary(D, args.out)
    return 0


if __name__ == "__main__":
    sys.exit(main())

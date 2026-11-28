"""Builds Provenance's cosmicscores.json: cosmic class score per stellar mission at bronze.

The game data has no column for it, so this comes from measured runs: ICE's MissionScores.csv
(github.com/LeontopodiumNivale14/Ices-Cosmic-Exploration, ICE/Resources), used with its authors' agreement.
Provenance replaces each number with what its own runs measure (MissionRecord.Score).

Usage: python build.py MissionScores.csv ../../plugins/Provenance/Resources/cosmicscores.json YYYY-MM-DD
"""
import csv
import json
import sys


def main(source, target, generated):
    scores = {}
    with open(source, encoding="utf-8-sig", newline="") as f:
        for row in csv.DictReader(f):
            try:
                mission, score = int(row["MissionID"]), int(row["Score"] or 0)
            except ValueError:
                continue
            if mission > 0 and score > 0:
                scores[str(mission)] = score
    out = {
        "source": "measured class score per stellar mission at bronze (ICE's MissionScores.csv), read by tools/CosmicScores",
        "generated": generated,
        "scores": dict(sorted(scores.items(), key=lambda kv: int(kv[0]))),
    }
    with open(target, "w", encoding="utf-8", newline="\n") as f:
        json.dump(out, f, separators=(",", ":"))
    print(f"{len(scores)} missions written to {target}")


if __name__ == "__main__":
    main(*sys.argv[1:4])

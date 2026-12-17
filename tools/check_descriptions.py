"""Checks the movie description lines in a language file (movie_NN_line_NN keys).

Usage: python tools/check_descriptions.py [lang/en.json] [words per minute, default 260]
Reports wrong times, gaps in the numbering, lines still being spoken when the next starts, and
lines that overlap the English dialogue (tools/movie_dialogue_times.json, read from the game's
own movie timelines; the two other groups in it are the Japanese voice tracks).
"""
import json
import os
import re
import sys

path = sys.argv[1] if len(sys.argv) > 1 else "lang/en.json"
words_per_second = float(sys.argv[2] if len(sys.argv) > 2 else 260) / 60
dialogue = json.load(open(os.path.join(os.path.dirname(os.path.abspath(__file__)), "movie_dialogue_times.json")))
TOLERANCE = 0.1
movies = {}
for key, value in json.load(open(path, encoding="utf-8")).items():
    match = re.fullmatch(r"(movie_\d+)_line_(\d+)", key)
    if not match:
        continue
    line = re.fullmatch(r"(\d+):(\d\d(?:\.\d+)?) (.+)", value)
    if not line:
        print(f"BAD TIME {key}: {value}")
        continue
    movies.setdefault(match[1], []).append(
        (int(match[2]), int(line[1]) * 60 + float(line[2]), line[3]))

for movie, lines in sorted(movies.items()):
    problems = 0
    for position, (number, start, text) in enumerate(lines):
        if number != position + 1:
            problems += 1
            print(f"{movie} line {number}: expected number {position + 1}")
        end = start + len(text.split()) / words_per_second
        for spoken_start, spoken_end in dialogue.get(movie, {}).get("english", []):
            overlap = min(end, spoken_end) - max(start, spoken_start)
            if overlap > TOLERANCE:
                problems += 1
                print(f"{movie} line {number}: {overlap:.1f} s over dialogue {spoken_start}-{spoken_end}")
        if position + 1 < len(lines):
            spare = lines[position + 1][1] - end
            if spare < 0:
                problems += 1
                print(f"{movie} line {number}: runs {-spare:.1f} s into the next line")
    print(f"{movie}: {len(lines)} lines, {sum(len(l[2].split()) for l in lines)} words, {problems} problems")

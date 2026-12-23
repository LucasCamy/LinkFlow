"""Diagnóstico offline do PRO X Wireless. Não abre o dispositivo nem consulta o G HUB."""

import argparse
import csv
from collections import deque
from datetime import datetime, timedelta, timezone
from math import isfinite
from pathlib import Path
from statistics import median

DISCHARGING, CHARGING, FULL = 1, 3, 7
WINDOW_GAP = timedelta(seconds=12)
# CSV antigo não identifica reconexões. Limitar a inferência de continuidade.
LEGACY_GAP = timedelta(minutes=5)


def read_curve(path):
    points = []
    with path.open(encoding="utf-8-sig", newline="") as stream:
        for row in csv.reader(stream):
            mv, percent = map(float, row)
            if not isfinite(mv) or not 0 <= percent <= 100:
                raise ValueError(f"Calibração inválida em {path}")
            if points and (mv <= points[-1][0] or percent < points[-1][1]):
                raise ValueError(f"Curva fora de ordem em {path}")
            points.append((mv, percent))
    if len(points) < 2:
        raise ValueError(f"Curva incompleta em {path}")
    return points


def interpolate(curve, mv):
    for (x, y), (end, value) in zip(curve, curve[1:]):
        if x <= mv <= end:
            return y + (mv - x) * (value - y) / (end - x)
    return None


def parse(row):
    if len(row) not in (3, 4):
        raise ValueError("Colunas inválidas")
    session = row[3].strip() if len(row) == 4 else None
    time = datetime.fromisoformat(row[0])
    mv, state = int(row[1]), int(row[2])
    if time.tzinfo is None or session == "" or not 3100 <= mv <= 4400:
        raise ValueError("Amostra inválida")
    return time.astimezone(timezone.utc), mv, state, session


def batches(rows, discharge, ascending):
    window = deque(maxlen=15)
    previous = state = session = anchor = None
    count = 0
    for row in rows:
        try:
            time, mv, current, key = parse(row)
        except (ValueError, OverflowError):
            continue

        if session != key:
            previous = state = anchor = None
            session = key
        if previous is not None and time <= previous:
            continue

        gap = time - previous if previous is not None else timedelta(0)
        previous = time
        if current not in (DISCHARGING, CHARGING, FULL):
            # Estado desconhecido ou desconexão. Não atravessar essa fronteira.
            state = anchor = None
            continue

        if gap > WINDOW_GAP:
            # Descartar tensão antiga mesmo que a carga ainda seja a mesma.
            window.clear()
            count = 0
            if key is None and gap > LEGACY_GAP:
                anchor = None

        if current != state:
            anchor = None
            if state == DISCHARGING and current == CHARGING and len(window) >= 3:
                reference = median(window)
                if abs(mv - window[-1]) <= 3 and abs(mv - reference) <= 6:
                    reference = (mv + window[-1]) / 2
                anchor = interpolate(discharge, reference)
            window.clear()
            count = 0
            state = current

        window.append(mv)
        count += 1
        if count % 5:
            continue
        voltage = median(window)
        estimate = None
        if state == DISCHARGING:
            estimate = interpolate(discharge, voltage)
        elif state == FULL:
            estimate = 100
        elif anchor is not None and voltage < 4200:
            raw = interpolate(ascending, voltage)
            if raw is not None:
                estimate = max(anchor, raw)
        yield time.isoformat(), voltage, state, estimate


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("directory", type=Path, help="Pasta do diagnóstico com os três CSVs")
    directory = parser.parse_args().directory
    discharge = read_curve(directory / "curve.csv")
    ascending = read_curve(directory / "ascending.csv")
    with (directory / "readings.csv").open(encoding="utf-8-sig", newline="") as stream:
        for time, mv, state, estimate in batches(csv.reader(stream), discharge, ascending):
            label = "indisponível" if estimate is None else f"{estimate:.2f}%"
            print(f"{time} {mv:g} mV estado={state} {label}")


if __name__ == "__main__":
    main()

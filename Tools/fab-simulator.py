"""Run the pinned simulator on Windows for a fresh local demonstration."""
import json
from math import ceil
from pathlib import Path
import sys
from types import ModuleType


def enable_windows_support(config_path):
    config = json.loads(Path(config_path).read_text(encoding="utf-8"))
    if config.get("checkpoint") or config.get("checkpoints"):
        raise SystemExit("This Windows launcher supports fresh runs without checkpoints.")

    # The upstream import is unconditional, although peak RSS is only used
    # by checkpoint writers. Any attempted use still fails on Windows.
    sys.modules["resource"] = ModuleType("resource")

    from fab_sim import history_archive

    class WindowsHistoryArchive(history_archive.HistoryArchive):
        def __init__(self, *args, **kwargs):
            kwargs["deferred_sync"] = False
            super().__init__(*args, **kwargs)

        def _sync_directory(self, directory=None):
            # Regular archive files are fsynced individually. NTFS directories
            # cannot be opened through the upstream POSIX O_DIRECTORY path.
            pass

    history_archive.HistoryArchive = WindowsHistoryArchive


def report_live_frontier():
    from fab_sim import runner

    class ReportingPacer(runner.Pacer):
        def __init__(self, **kwargs):
            super().__init__(**kwargs)
            if self.rate not in (1, 60) or self.publisher is not None:
                raise ValueError("Live requires 1x or 60x pacing and local event output.")
            self.next_report = self.origin

        def wait_for(self, simulation_time_us):
            settled_us = self.last_tick
            sleep = self.sleep

            def sleep_with_reports(duration):
                deadline = self.clock() + duration
                while True:
                    now = self.clock()
                    remaining = deadline - now
                    if remaining <= 0:
                        return
                    # The previous tick is settled and there are no scheduled events
                    # before the next tick. Leave that next tick for the simulator.
                    if now >= self.next_report:
                        frontier_us = simulation_time_us - ceil(remaining * float(self.rate) * 1_000_000)
                        if frontier_us >= settled_us:
                            print(json.dumps({"schema": "fab-live-frontier-v1", "now_us": frontier_us}),
                                  file=sys.stderr, flush=True)
                            self.next_report = now + 0.25
                    sleep(min(remaining, 0.25))

            self.sleep = sleep_with_reports
            try:
                return super().wait_for(simulation_time_us)
            finally:
                self.sleep = sleep

    runner.Pacer = ReportingPacer


if __name__ == "__main__":
    if sys.platform == "win32":
        if len(sys.argv) < 2 or sys.argv[1] != "run" or "--resume-from" in sys.argv or "--checkpoint-interval-wall-seconds" in sys.argv:
            raise SystemExit("Use the Windows launcher for a fresh run.")
        enable_windows_support(sys.argv[sys.argv.index("--config") + 1])

    report_live_frontier()
    from fab_sim.cli import main

    raise SystemExit(main())

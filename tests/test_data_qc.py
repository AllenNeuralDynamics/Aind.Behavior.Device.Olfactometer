"""QC command and headless figures, without real data."""

import ast
import json
import pathlib
import tempfile
import unittest
from unittest import mock

from contraqctor import qc
from contraqctor.qc.results import ASSETS_FOLDER, RESULTS_FILE
from matplotlib.figure import Figure

import aind_behavior_device_olfactometer.data_qc as data_qc_package
from aind_behavior_device_olfactometer import data_contract
from aind_behavior_device_olfactometer.data_qc import DataQcCli, data_qc


class _Suite(qc.Suite):
    def test_passes(self):
        return self.pass_test(1, "ok")

    def test_with_figures(self):
        figs = {}
        for name in ("a", "b"):
            fig = Figure()
            fig.subplots().plot([0, 1], [0, 1])
            figs[name] = fig
        return self.fail_test(2, "bad", context={k: qc.ContextExportableObj(v) for k, v in figs.items()})


def _runner(_dataset):
    runner = qc.Runner()
    runner.add_suite(_Suite(), "Group")
    return runner


def _imports_pyplot(path: pathlib.Path) -> bool:
    for node in ast.walk(ast.parse(path.read_text(encoding="utf-8"))):
        if isinstance(node, ast.Import) and any(alias.name == "matplotlib.pyplot" for alias in node.names):
            return True
        if isinstance(node, ast.ImportFrom) and (
            node.module == "matplotlib.pyplot"
            or (node.module == "matplotlib" and any(alias.name == "pyplot" for alias in node.names))
        ):
            return True
    return False


class DataQcCliTests(unittest.TestCase):
    def test_output_path_writes_results_and_one_png_per_figure(self):
        with tempfile.TemporaryDirectory() as tmp:
            output = pathlib.Path(tmp) / "qc"
            with (
                mock.patch.object(data_contract, "dataset", lambda path, version=None: None),
                mock.patch.object(data_qc, "make_qc_runner", _runner),
            ):
                DataQcCli(data_path=tmp, output_path=output).cli_cmd()
            results = json.loads((output / RESULTS_FILE).read_text(encoding="utf-8"))
            self.assertEqual(sorted(r["status"] for r in results["results"]), ["failed", "passed"])
            self.assertEqual(len(list((output / ASSETS_FOLDER).glob("*.png"))), 2)

    def test_version_is_read_from_the_session(self):
        calls = []

        def _dataset(path, version=None):
            calls.append(version)

        with (
            tempfile.TemporaryDirectory() as tmp,
            mock.patch.object(data_contract, "dataset", _dataset),
            mock.patch.object(data_qc, "make_qc_runner", lambda _dataset: qc.Runner()),
        ):
            DataQcCli(data_path=tmp).cli_cmd()
        self.assertEqual(calls, [None])


class HeadlessTests(unittest.TestCase):
    def test_qc_does_not_import_pyplot(self):
        root = pathlib.Path(data_qc_package.__file__).parent
        offenders = [p.name for p in root.rglob("*.py") if _imports_pyplot(p)]
        self.assertEqual(offenders, [], "Build figures with matplotlib.figure.Figure, not pyplot")


if __name__ == "__main__":
    unittest.main()

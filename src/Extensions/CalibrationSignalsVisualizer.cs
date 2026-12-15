using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Numerics;
using AllenNeuralDynamics.Core.Design;
using Bonsai;
using Hexa.NET.ImGui;
using Hexa.NET.ImPlot;

namespace AllenNeuralDynamics.OlfactometerCalibration
{
    [Combinator]
    [WorkflowElementCategory(ElementCategory.Combinator)]
    [Description("Draws the continuous calibration signals on every frame tick: the PID with the valve-open times shaded, the odor and carrier flows with their setpoints, odor changes, and a setpoint-vs-measured table. The time window is editable under the plot. Source1 = the frame tick; Source2 = the calibration recorder.")]
    public class CalibrationSignalsVisualizer
    {
        internal static readonly Vector4 PidColor = new Vector4(0.31f, 0.76f, 0.97f, 1f);
        internal static readonly Vector4 OdorColor = new Vector4(0.51f, 0.78f, 0.52f, 1f);
        internal static readonly Vector4 CarrierColor = new Vector4(0.73f, 0.41f, 0.78f, 1f);
        const int MaxPoints = 4000;

        bool visible = true;
        [Description("Whether the signals are drawn.")]
        public bool Visible
        {
            get { return visible; }
            set { visible = value; }
        }

        double windowSeconds = 30;
        [Description("The time window shown, in seconds (1 to 300).")]
        public double WindowSeconds
        {
            get { return windowSeconds; }
            set { windowSeconds = ClampWindow(value); }
        }

        bool pidAutoScale = true;
        [Description("Whether the PID axis fits the visible trace on every frame. Turn off to use PidMin and PidMax.")]
        public bool PidAutoScale
        {
            get { return pidAutoScale; }
            set { pidAutoScale = value; }
        }

        double pidMin = 0;
        [Description("The bottom of the PID axis when PidAutoScale is off.")]
        public double PidMin
        {
            get { return pidMin; }
            set { if (!double.IsNaN(value)) pidMin = value; }
        }

        double pidMax = 4000;
        [Description("The top of the PID axis when PidAutoScale is off.")]
        public double PidMax
        {
            get { return pidMax; }
            set { if (!double.IsNaN(value)) pidMax = value; }
        }

        // The limits the PID axis showed on the last frame, so turning auto off keeps the current view.
        double shownPidMin = double.NaN, shownPidMax = double.NaN;

        static double ClampWindow(double value)
        {
            if (double.IsNaN(value)) return 30;
            return Math.Max(1, Math.Min(CalibrationRecorder.KeepSeconds - 30, Math.Abs(Math.Round(value))));
        }

        public IObservable<TTick> Process<TTick>(IObservable<TTick> frames, IObservable<CalibrationRecorder> recorder)
        {
            return RecorderDrawing.Draw(frames, recorder, () => Visible, Draw);
        }

        struct Series
        {
            public double[] T;
            public double[] V;
        }

        static Series Copy(RollingSeries series, double from)
        {
            var s = new Series();
            series.CopyFrom(from, MaxPoints, out s.T, out s.V);
            return s;
        }

        static double Last(Series s)
        {
            return s.V.Length > 0 ? s.V[s.V.Length - 1] : double.NaN;
        }

        void Draw(CalibrationRecorder recorder)
        {
            if (recorder == null)
            {
                ImGuiWidgets.ColoredText(ImGuiWidgets.Muted, "Waiting for data…");
                return;
            }

            var window = WindowSeconds;
            double now, flowmeter;
            bool hasFlowmeter, hasOdor;
            Series pid, odor, odorTarget, carrier, carrierTarget;
            var intervals = new List<OpenInterval>();
            var labels = new List<TimeLabel>();
            string odorName = "odor";
            string odorLabel = "Odor";
            lock (recorder.Sync)
            {
                now = recorder.LatestTime;
                var from = now - window;
                pid = Copy(recorder.Pid, from);
                odor = Copy(recorder.OdorFlow, from);
                odorTarget = Copy(recorder.OdorTarget, from);
                carrier = Copy(recorder.CarrierFlow, from);
                carrierTarget = Copy(recorder.CarrierTarget, from);
                foreach (var i in recorder.Intervals) if (double.IsNaN(i.End) || i.End >= from) intervals.Add(i);
                foreach (var l in recorder.Labels) labels.Add(l);
                flowmeter = recorder.Flowmeter;
                hasFlowmeter = recorder.HasFlowmeter;
                hasOdor = recorder.HasOdor;
                if (hasOdor) { odorName = recorder.CurrentOdor.ToString(); odorLabel = recorder.CurrentOdor.LongName; }
            }

            var avail = ImGui.GetContentRegionAvail();
            var tableHeight = ImGui.GetTextLineHeightWithSpacing() * (hasFlowmeter ? 5.5f : 4.5f);
            var plotHeight = Math.Max(ImGuiDpi.Px(120f), avail.Y - tableHeight - ImGuiDpi.Px(30f));
            Vector2 plotPos = Vector2.Zero, plotSize = Vector2.Zero;
            var plotted = false;
            if (ImPlot.BeginPlot("##Signals", new Vector2(-1, plotHeight), ImPlotFlags.NoMenus | ImPlotFlags.NoBoxSelect))
            {
                plotted = true;
                ImPlot.SetupAxis(ImAxis.X1, (string)null, ImPlotAxisFlags.NoTickLabels);
                ImPlot.SetupAxisLimits(ImAxis.X1, now - window, now, ImPlotCond.Always);
                var fixedPid = !PidAutoScale && PidMax > PidMin;
                ImPlot.SetupAxis(ImAxis.Y1, "PID", fixedPid ? ImPlotAxisFlags.None : ImPlotAxisFlags.AutoFit);
                if (fixedPid) ImPlot.SetupAxisLimits(ImAxis.Y1, PidMin, PidMax, ImPlotCond.Always);
                ImPlot.SetupAxis(ImAxis.Y2, "ml/min", ImPlotAxisFlags.AutoFit | ImPlotAxisFlags.Opposite);
                ImPlot.SetupAxis(ImAxis.Y3, (string)null, ImPlotAxisFlags.NoDecorations | ImPlotAxisFlags.Lock);
                ImPlot.SetupAxisLimits(ImAxis.Y3, 0, 1, ImPlotCond.Always);
                ImPlot.SetupLegend(ImPlotLocation.NorthWest, ImPlotLegendFlags.Horizontal);

                // Valve-open shading and odor labels behind the traces, on the hidden 0-1 axis.
                ImPlot.SetAxes(ImAxis.X1, ImAxis.Y3);
                for (int i = 0; i < intervals.Count; i++)
                {
                    var end = double.IsNaN(intervals[i].End) ? now : intervals[i].End;
                    Shade("##valve" + i, intervals[i].Start, end, ImGuiWidgets.Warning);
                }
                foreach (var label in labels)
                {
                    if (label.Time < now - window) continue;
                    PlotHelpers.Line("##odorchange", new[] { label.Time, label.Time }, new[] { 0.0, 1.0 }, ImGuiWidgets.Muted, 1f);
                    ImPlot.PlotText(label.Text, label.Time, 0.04, new Vector2(ImGuiDpi.Px(4f), 0), ImPlotTextFlags.None);
                }

                ImPlot.SetAxes(ImAxis.X1, ImAxis.Y2);
                PlotHelpers.Line("carrier setpoint", carrierTarget.T, carrierTarget.V, Faded(CarrierColor), 1f);
                PlotHelpers.Line("carrier " + "0·3", carrier.T, carrier.V, CarrierColor, 1.5f);
                PlotHelpers.Line("odor setpoint", odorTarget.T, odorTarget.V, Faded(OdorColor), 1f);
                PlotHelpers.Line("odor " + odorName, odor.T, odor.V, OdorColor, 1.5f);

                ImPlot.SetAxes(ImAxis.X1, ImAxis.Y1);
                PlotHelpers.Line("PID", pid.T, pid.V, PidColor, 1.6f);
                var limits = ImPlot.GetPlotLimits(ImAxis.X1, ImAxis.Y1);
                shownPidMin = limits.Y.Min;
                shownPidMax = limits.Y.Max;
                plotPos = ImPlot.GetPlotPos();
                plotSize = ImPlot.GetPlotSize();
                ImPlot.EndPlot();
            }
            if (plotted) WindowBox(plotPos, plotSize);

            // Fixed column weights: with SizingStretchProp the widths follow the content, so the
            // columns shifted every time a number changed width.
            var flags = ImGuiTableFlags.RowBg | ImGuiTableFlags.BordersInnerH | ImGuiTableFlags.SizingStretchSame;
            if (ImGui.BeginTable("##Setpoints", 4, flags))
            {
                ImGui.TableSetupColumn("Flow (ml/min)", ImGuiTableColumnFlags.WidthStretch, 2.4f);
                ImGui.TableSetupColumn("Setpoint", ImGuiTableColumnFlags.WidthStretch, 1f);
                ImGui.TableSetupColumn("Measured", ImGuiTableColumnFlags.WidthStretch, 1f);
                ImGui.TableSetupColumn("Δ", ImGuiTableColumnFlags.WidthStretch, 1f);
                ImGui.TableHeadersRow();
                FlowRow(odorLabel, Last(odorTarget), Last(odor));
                FlowRow("Olfactometer: 0  Carrier", Last(carrierTarget), Last(carrier));
                if (hasFlowmeter)
                {
                    var total = Last(odorTarget) + Last(carrierTarget);
                    FlowRow("Alicat flowmeter", total, flowmeter);
                }
                ImGui.EndTable();
            }
        }

        static Vector4 Faded(Vector4 color)
        {
            color.W = 0.45f;
            return color;
        }

        static unsafe void Shade(string id, double start, double end, Vector4 color)
        {
            var x = new[] { start, end };
            var y = new[] { 1.0, 1.0 };
            ImPlot.SetNextFillStyle(color, 0.18f);
            fixed (double* px = x)
            fixed (double* py = y)
            {
                ImPlot.PlotShaded(id, px, py, 2);
            }
        }

        static void FlowRow(string name, double setpoint, double measured)
        {
            ImGui.TableNextRow();
            ImGui.TableNextColumn();
            ImGui.TextUnformatted(name);
            ImGui.TableNextColumn();
            ImGui.TextUnformatted(double.IsNaN(setpoint) ? "—" : setpoint.ToString("0.0"));
            ImGui.TableNextColumn();
            ImGui.TextUnformatted(double.IsNaN(measured) ? "—" : measured.ToString("0.0"));
            ImGui.TableNextColumn();
            if (double.IsNaN(setpoint) || double.IsNaN(measured) || setpoint <= 0)
            {
                ImGui.TextUnformatted("—");
                return;
            }
            var delta = (measured - setpoint) / setpoint * 100;
            var color = Math.Abs(delta) <= 5 ? ImGuiWidgets.Good : Math.Abs(delta) <= 15 ? ImGuiWidgets.Warning : ImGuiWidgets.Bad;
            ImGuiWidgets.ColoredText(color, (delta >= 0 ? "+" : "") + delta.ToString("0.0") + "%");
        }

        // The window, in seconds, as an editable box under the left end of the time axis (as in the
        // VR Foraging ethogram).
        void WindowBox(Vector2 plotPos, Vector2 plotSize)
        {
            var boxWidth = ImGuiDpi.Px(52f);
            var after = ImGui.GetCursorScreenPos();
            var left = Math.Max(ImGui.GetWindowPos().X + ImGuiDpi.Px(4f), plotPos.X - boxWidth * 0.5f);
            ImGui.SetCursorScreenPos(new Vector2(left, plotPos.Y + plotSize.Y + ImGuiDpi.Px(2f)));
            ImGui.SetNextItemWidth(boxWidth);
            var seconds = WindowSeconds;
            ImGui.InputDouble("##SignalsWindow", ref seconds, 0, 0, "-%.0f s");
            if (ImGui.IsItemHovered()) ImGui.SetTooltip("Seconds shown. Click to edit.");
            if (ImGui.IsItemDeactivatedAfterEdit()) WindowSeconds = seconds;
            ImGui.SameLine();
            ImGuiWidgets.ColoredText(ImGuiWidgets.Muted, "now");
            PidScaleControls(plotPos, plotSize);
            ImGui.SetCursorScreenPos(after);
            ImGui.Dummy(new Vector2(0, ImGui.GetFrameHeight()));
        }

        // The PID axis range, right-aligned on the same line as the window box: "auto" fits the
        // trace on every frame; unticked, the axis stays at min..max (seeded from the current view).
        void PidScaleControls(Vector2 plotPos, Vector2 plotSize)
        {
            var boxWidth = ImGuiDpi.Px(64f);
            // Bonsai's script compiler cannot read ImGui.GetStyle() spacing (ref returns), so use the default style's.
            var spacing = ImGuiDpi.Px(8f);
            var auto = PidAutoScale;
            var width = ImGui.CalcTextSize("PID y").X + spacing
                + ImGui.GetFrameHeight() + ImGuiDpi.Px(4f) + ImGui.CalcTextSize("auto").X;
            if (!auto) width += 2 * (spacing + boxWidth) + spacing + ImGui.CalcTextSize("to").X;
            ImGui.SameLine();
            ImGui.SetCursorScreenPos(new Vector2(plotPos.X + plotSize.X - width, ImGui.GetCursorScreenPos().Y));
            ImGuiWidgets.ColoredText(ImGuiWidgets.Muted, "PID y");
            ImGui.SameLine();
            if (ImGui.Checkbox("auto##PidAuto", ref auto))
            {
                if (!auto && !double.IsNaN(shownPidMin) && shownPidMax > shownPidMin)
                {
                    PidMin = Math.Round(shownPidMin, 3);
                    PidMax = Math.Round(shownPidMax, 3);
                }
                PidAutoScale = auto;
            }
            if (ImGui.IsItemHovered()) ImGui.SetTooltip("Fit the PID axis to the trace on every frame. Untick to hold it at a fixed range.");
            if (auto) return;
            ImGui.SameLine();
            ImGui.SetNextItemWidth(boxWidth);
            var min = PidMin;
            ImGui.InputDouble("##PidMin", ref min, 0, 0, "%.4g");
            if (ImGui.IsItemDeactivatedAfterEdit() && min < PidMax) PidMin = min;
            ImGui.SameLine();
            ImGuiWidgets.ColoredText(ImGuiWidgets.Muted, "to");
            ImGui.SameLine();
            ImGui.SetNextItemWidth(boxWidth);
            var max = PidMax;
            ImGui.InputDouble("##PidMax", ref max, 0, 0, "%.4g");
            if (ImGui.IsItemDeactivatedAfterEdit() && max > PidMin) PidMax = max;
        }
    }

    static class PlotHelpers
    {
        public static unsafe void Line(string label, double[] x, double[] y, Vector4 color, float weight)
        {
            if (x.Length == 0) return;
            ImPlot.SetNextLineStyle(color, ImGuiDpi.Px(weight));
            fixed (double* px = x)
            fixed (double* py = y)
            {
                ImPlot.PlotLine(label, px, py, x.Length);
            }
        }
    }
}

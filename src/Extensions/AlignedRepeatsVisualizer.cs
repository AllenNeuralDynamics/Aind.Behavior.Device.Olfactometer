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
    [Description("Draws a scrollable strip of PID plots aligned to valve onset, one card per odor channel, repeats overlaid, with tabs for the end-valve and odor-valve phases. Source1 = the frame tick; Source2 = the calibration recorder.")]
    public class AlignedRepeatsVisualizer
    {
        bool visible = true;
        [Description("Whether the strip is drawn.")]
        public bool Visible
        {
            get { return visible; }
            set { visible = value; }
        }

        float cardHeight = 110;
        [Description("The height of each plot, in pixels at 96 DPI.")]
        public float CardHeight
        {
            get { return cardHeight; }
            set { cardHeight = Math.Max(40, value); }
        }

        double baselineMilliseconds = 200;
        [Description("With baseline subtraction on, the mean PID over this many milliseconds before each valve toggle is subtracted from that repeat (1 to 500 ms).")]
        public double BaselineMilliseconds
        {
            get { return baselineMilliseconds; }
            set { baselineMilliseconds = ClampBaseline(value); }
        }

        bool subtractBaseline;
        [Description("Whether each repeat is drawn minus its baseline (see BaselineMilliseconds), so every trace starts at 0.")]
        public bool SubtractBaseline
        {
            get { return subtractBaseline; }
            set { subtractBaseline = value; }
        }

        static double ClampBaseline(double value)
        {
            if (double.IsNaN(value)) return 200;
            return Math.Max(1, Math.Min(RepeatTrace.Before * 1000, Math.Round(Math.Abs(value))));
        }

        bool follow = true;
        bool sharedY;
        int selectionVersion;
        long followedCard = -1;

        public IObservable<TTick> Process<TTick>(IObservable<TTick> frames, IObservable<CalibrationRecorder> recorder)
        {
            return RecorderDrawing.Draw(frames, recorder, () => Visible, Draw);
        }

        sealed class Card
        {
            public OdorChannelInfo Info;
            public List<double[]> T = new List<double[]>();
            public List<double[]> V = new List<double[]>();
            public List<double> Peaks = new List<double>();
            public List<double> T50s = new List<double>();
            public bool Current;
        }

        void Draw(CalibrationRecorder recorder)
        {
            if (recorder == null || recorder.Schedule == null)
            {
                ImGuiWidgets.ColoredText(ImGuiWidgets.Muted, "Waiting for the rig…");
                return;
            }

            if (ImGui.BeginTabBar("##Phases"))
            {
                Tab(recorder, "End-valve toggle (P1)", CalibrationRecorder.EndValvePhase);
                Tab(recorder, "Odor-valve toggle (P2)", CalibrationRecorder.OdorValvePhase);
                ImGui.EndTabBar();
            }
        }

        void Tab(CalibrationRecorder recorder, string title, int phase)
        {
            // Select the running phase's tab when following.
            var flags = ImGuiTabItemFlags.None;
            if (follow && recorder.Phase == phase && followedCard != Key(recorder, phase)) flags |= ImGuiTabItemFlags.SetSelected;
            if (!ImGui.BeginTabItem(title, flags)) return;
            ImGui.Checkbox("follow current odor", ref follow);
            ImGui.SameLine();
            ImGui.Checkbox("shared y", ref sharedY);
            ImGui.SameLine();
            ImGui.Checkbox("subtract baseline", ref subtractBaseline);
            if (ImGui.IsItemHovered()) ImGui.SetTooltip("Subtract from each repeat its mean PID over the window before the valve toggle, so every trace starts at 0.");
            ImGui.SameLine();
            ImGui.BeginDisabled(!subtractBaseline);
            ImGui.SetNextItemWidth(ImGuiDpi.Px(64f));
            var ms = BaselineMilliseconds;
            ImGui.InputDouble("##BaselineMs", ref ms, 0, 0, "%.0f ms");
            if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled)) ImGui.SetTooltip("Baseline window before each valve toggle (1 to " + (RepeatTrace.Before * 1000).ToString("0") + " ms). Click to edit.");
            if (ImGui.IsItemDeactivatedAfterEdit()) BaselineMilliseconds = ms;
            ImGui.EndDisabled();
            Strip(recorder, phase);
            ImGui.EndTabItem();
        }

        static long Key(CalibrationRecorder recorder, int phase)
        {
            if (!recorder.HasOdor) return -1;
            return ((long)phase << 32) | ((long)recorder.CurrentOdor.Olfactometer << 16) | (uint)recorder.CurrentOdor.Channel;
        }

        void Strip(CalibrationRecorder recorder, int phase)
        {
            var schedule = recorder.Schedule;
            var cards = new List<Card>();
            long currentKey;
            lock (recorder.Sync)
            {
                currentKey = Key(recorder, recorder.Phase);
                foreach (var info in schedule.OdorChannels)
                {
                    var card = new Card { Info = info };
                    card.Current = recorder.HasOdor && recorder.Phase == phase && recorder.CurrentOdor.Equals(info.Key);
                    foreach (var repeat in recorder.GetRepeats(info.Key, phase))
                    {
                        double[] t, v;
                        repeat.Copy(out t, out v);
                        if (subtractBaseline) v = repeat.CopyBaselineSubtracted(BaselineMilliseconds / 1000.0);
                        card.T.Add(t);
                        card.V.Add(v);
                        if (repeat.Complete)
                        {
                            card.Peaks.Add(repeat.Peak);
                            card.T50s.Add(repeat.T50);
                        }
                    }
                    cards.Add(card);
                }
            }

            double yMin = double.PositiveInfinity, yMax = double.NegativeInfinity;
            if (sharedY)
            {
                foreach (var card in cards)
                    foreach (var v in card.V)
                        foreach (var x in v)
                        {
                            yMin = Math.Min(yMin, x);
                            yMax = Math.Max(yMax, x);
                        }
            }

            var scrollToSelection = recorder.SelectionVersion != selectionVersion;
            selectionVersion = recorder.SelectionVersion;
            var scrollToCurrent = follow && currentKey != followedCard;
            if (scrollToCurrent) followedCard = currentKey;

            if (!ImGui.BeginChild("##Strip", Vector2.Zero, ImGuiChildFlags.None)) { ImGui.EndChild(); return; }
            for (int c = 0; c < cards.Count; c++)
            {
                var card = cards[c];
                var info = card.Info;
                ImGui.PushID(c);
                var start = ImGui.GetCursorScreenPos();
                DrawHeader(card, schedule.Repeats);
                if (ImPlot.BeginPlot("##Card", new Vector2(-1, ImGuiDpi.Px(CardHeight)), ImPlotFlags.NoMenus | ImPlotFlags.NoBoxSelect | ImPlotFlags.NoLegend | ImPlotFlags.NoMouseText))
                {
                    ImPlot.SetupAxis(ImAxis.X1, (string)null, ImPlotAxisFlags.None);
                    ImPlot.SetupAxisLimits(ImAxis.X1, -RepeatTrace.Before, RepeatTrace.After, ImPlotCond.Always);
                    ImPlot.SetupAxis(ImAxis.Y1, (string)null, sharedY && yMax > yMin ? ImPlotAxisFlags.None : ImPlotAxisFlags.AutoFit);
                    if (sharedY && yMax > yMin) ImPlot.SetupAxisLimits(ImAxis.Y1, yMin, yMax, ImPlotCond.Always);
                    ImPlot.SetupAxis(ImAxis.Y3, (string)null, ImPlotAxisFlags.NoDecorations | ImPlotAxisFlags.Lock);
                    ImPlot.SetupAxisLimits(ImAxis.Y3, 0, 1, ImPlotCond.Always);
                    ImPlot.SetAxes(ImAxis.X1, ImAxis.Y3);
                    ShadeOn(schedule.TimeOn);
                    ImPlot.SetAxes(ImAxis.X1, ImAxis.Y1);
                    for (int i = 0; i < card.T.Count; i++)
                    {
                        var newest = i == card.T.Count - 1;
                        var color = CalibrationSignalsVisualizer.PidColor;
                        color.W = newest ? 1f : 0.45f;
                        PlotHelpers.Line("##r" + i, card.T[i], card.V[i], color, newest ? 1.6f : 1f);
                    }
                    ImPlot.EndPlot();
                }
                ImGui.Spacing();
                var scrollHere = (scrollToSelection && info.Key.Equals(recorder.SelectedChannel)) || (scrollToCurrent && card.Current);
                if (scrollHere)
                {
                    var end = ImGui.GetCursorScreenPos();
                    ImGui.SetCursorScreenPos(start);
                    ImGui.SetScrollHereY(0f);
                    ImGui.SetCursorScreenPos(end);
                    ImGui.Dummy(Vector2.Zero);
                }
                ImGui.PopID();
            }
            ImGui.EndChild();
        }

        static void DrawHeader(Card card, int repeats)
        {
            var info = card.Info;
            if (card.Current) ImGuiWidgets.ColoredText(ImGuiWidgets.Warning, info.Key.LongName + "  " + info.DisplayName);
            else ImGui.TextUnformatted(info.Key.LongName + "  " + info.DisplayName);
            var count = card.T.Count;
            string status;
            Vector4 statusColor;
            if (count == 0)
            {
                status = "pending";
                statusColor = ImGuiWidgets.Muted;
            }
            else
            {
                status = count + "/" + repeats;
                if (card.Peaks.Count > 0) status += " · peak " + Mean(card.Peaks).ToString("0.###") + " · t50 " + (Mean(card.T50s) * 1000).ToString("0") + " ms";
                statusColor = count > repeats ? ImGuiWidgets.Bad : card.Current ? ImGuiWidgets.Warning : ImGuiWidgets.Good;
                if (count > repeats) status += " · extra opening!";
            }
            var width = ImGui.CalcTextSize(status).X;
            ImGui.SameLine();
            ImGui.SetCursorPosX(ImGui.GetCursorPosX() + Math.Max(0, ImGui.GetContentRegionAvail().X - width));
            ImGuiWidgets.ColoredText(statusColor, status);
        }

        static double Mean(List<double> values)
        {
            double sum = 0;
            int n = 0;
            foreach (var v in values)
            {
                if (double.IsNaN(v)) continue;
                sum += v;
                n++;
            }
            return n > 0 ? sum / n : double.NaN;
        }


        static unsafe void ShadeOn(double timeOn)
        {
            var x = new[] { 0.0, timeOn };
            var y = new[] { 1.0, 1.0 };
            ImPlot.SetNextFillStyle(ImGuiWidgets.Warning, 0.12f);
            fixed (double* px = x)
            fixed (double* py = y)
            {
                ImPlot.PlotShaded("##on", px, py, 2);
            }
            PlotHelpers.Line("##onset", new[] { 0.0, 0.0 }, new[] { 0.0, 1.0 }, ImGuiWidgets.Warning, 1f);
        }
    }
}

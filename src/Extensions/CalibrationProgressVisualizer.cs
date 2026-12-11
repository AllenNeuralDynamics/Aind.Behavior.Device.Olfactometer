using System;
using System.ComponentModel;
using System.Numerics;
using System.Reactive.Linq;
using AllenNeuralDynamics.Core.Design;
using Bonsai;
using Hexa.NET.ImGui;

namespace AllenNeuralDynamics.OlfactometerCalibration
{
    [Combinator]
    [WorkflowElementCategory(ElementCategory.Combinator)]
    [Description("Draws the calibration progress on every frame tick: phase, current odor, repeat, valve state, progress and time left. Source1 = the frame tick; Source2 = the calibration recorder.")]
    public class CalibrationProgressVisualizer
    {
        bool visible = true;
        [Description("Whether the progress is drawn.")]
        public bool Visible
        {
            get { return visible; }
            set { visible = value; }
        }

        public IObservable<TTick> Process<TTick>(IObservable<TTick> frames, IObservable<CalibrationRecorder> recorder)
        {
            return RecorderDrawing.Draw(frames, recorder, () => Visible, Draw);
        }

        static string PhaseText(int phase)
        {
            if (phase == CalibrationRecorder.EndValvePhase) return "Phase 1/2 · End-valve toggle";
            if (phase == CalibrationRecorder.OdorValvePhase) return "Phase 2/2 · Odor-valve toggle";
            return "Waiting to start";
        }

        static void Draw(CalibrationRecorder recorder)
        {
            if (recorder == null || recorder.Schedule == null)
            {
                ImGuiWidgets.ColoredText(ImGuiWidgets.Muted, "Waiting for the rig and task parameters…");
                return;
            }

            int phase, repeat, done, total;
            bool hasOdor, open;
            double openFor, left;
            OdorChannelInfo info;
            var schedule = recorder.Schedule;
            lock (recorder.Sync)
            {
                phase = recorder.Phase;
                hasOdor = recorder.HasOdor;
                info = hasOdor ? schedule.Find(recorder.CurrentOdor) : null;
                repeat = hasOdor ? recorder.GetRepeats(recorder.CurrentOdor, phase).Count : 0;
                open = recorder.StimulusOpen;
                openFor = recorder.LatestTime - recorder.StimulusOpenedAt;
                done = recorder.StepsDone();
                total = schedule.TotalSteps;
                left = schedule.EstimatedSecondsLeft(done);
            }

            ImGuiWidgets.Pill(PhaseText(phase), phase == 0 ? ImGuiWidgets.Muted : ImGuiWidgets.Primary, phase != 0);
            if (info != null)
            {
                ImGui.SameLine();
                ImGuiWidgets.ColoredText(ImGuiWidgets.Muted, "Olf " + info.Key.Olfactometer + " · Ch" + info.Key.Channel);
                ImGui.SameLine();
                ImGui.TextUnformatted(info.DisplayName);
                ImGui.SameLine();
                ImGuiWidgets.ColoredText(ImGuiWidgets.Muted, info.DilutionText + " · " + info.FlowRate.ToString("0") + " ml/min");
                ImGui.SameLine();
                ImGui.TextUnformatted("Repeat " + Math.Max(1, Math.Min(repeat, schedule.Repeats)) + "/" + schedule.Repeats);
                ImGui.SameLine();
                if (open)
                {
                    ImGuiWidgets.ColoredText(ImGuiWidgets.Warning, "■ VALVE OPEN " + Math.Max(0, openFor).ToString("0.0") + " / " + schedule.TimeOn.ToString("0.0") + " s");
                }
                else
                {
                    ImGuiWidgets.ColoredText(ImGuiWidgets.Muted, "□ valve closed");
                }
            }

            var fraction = total > 0 ? (float)done / total : 0f;
            var timeText = TimeSpan.FromSeconds(Math.Round(left)).ToString(@"mm\:ss");
            var suffix = "step " + done + "/" + total + " · ~" + timeText + " left";
            var suffixWidth = ImGui.CalcTextSize(suffix).X + ImGui.GetStyle().ItemSpacing.X;
            ImGui.ProgressBar(fraction, new Vector2(Math.Max(ImGuiDpi.Px(80f), ImGui.GetContentRegionAvail().X - suffixWidth), 0), "");
            ImGui.SameLine();
            ImGui.TextUnformatted(suffix);
        }
    }
}

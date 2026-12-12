using System;
using System.Collections.Generic;
using System.ComponentModel;
using AllenNeuralDynamics.Core.Design;
using Bonsai;
using Hexa.NET.ImGui;

namespace AllenNeuralDynamics.OlfactometerCalibration
{
    [Combinator]
    [WorkflowElementCategory(ElementCategory.Combinator)]
    [Description("Draws the rig's olfactometer channels (odorant, dilution, flow) with the calibration status of each phase on every frame tick. Clicking a row scrolls the aligned plots to it. Source1 = the frame tick; Source2 = the calibration recorder.")]
    public class OdorTableVisualizer
    {
        bool visible = true;
        [Description("Whether the table is drawn.")]
        public bool Visible
        {
            get { return visible; }
            set { visible = value; }
        }

        public IObservable<TTick> Process<TTick>(IObservable<TTick> frames, IObservable<CalibrationRecorder> recorder)
        {
            return RecorderDrawing.Draw(frames, recorder, () => Visible, Draw);
        }

        struct Row
        {
            public OdorChannelInfo Info;
            public int[] Count;
            public bool[] Running;
        }

        static void Draw(CalibrationRecorder recorder)
        {
            ImGuiWidgets.SectionHeader("Odors");
            if (recorder == null || recorder.Schedule == null)
            {
                ImGuiWidgets.ColoredText(ImGuiWidgets.Muted, "Waiting for the rig…");
                return;
            }

            var schedule = recorder.Schedule;
            var rows = new List<Row>();
            lock (recorder.Sync)
            {
                foreach (var info in schedule.AllChannels)
                {
                    var row = new Row { Info = info, Count = new int[3], Running = new bool[3] };
                    for (int phase = CalibrationRecorder.EndValvePhase; phase <= CalibrationRecorder.OdorValvePhase; phase++)
                    {
                        row.Count[phase] = recorder.GetRepeats(info.Key, phase).Count;
                        row.Running[phase] = recorder.HasOdor && recorder.Phase == phase && recorder.CurrentOdor.Equals(info.Key);
                    }
                    rows.Add(row);
                }
            }

            var flags = ImGuiTableFlags.RowBg | ImGuiTableFlags.BordersInnerH | ImGuiTableFlags.SizingFixedFit | ImGuiTableFlags.ScrollY;
            if (!ImGui.BeginTable("##Odors", 6, flags)) return;
            ImGui.TableSetupScrollFreeze(0, 1);
            ImGui.TableSetupColumn("Olf·Ch");
            ImGui.TableSetupColumn("Odorant", ImGuiTableColumnFlags.WidthStretch);
            ImGui.TableSetupColumn("Dil.");
            ImGui.TableSetupColumn("Flow");
            ImGui.TableSetupColumn("P1");
            ImGui.TableSetupColumn("P2");
            ImGui.TableHeadersRow();
            foreach (var row in rows)
            {
                var info = row.Info;
                ImGui.TableNextRow();
                ImGui.TableNextColumn();
                var current = row.Running[1] || row.Running[2];
                if (current) ImGui.TableSetBgColor(ImGuiTableBgTarget.RowBg0, ImGuiWidgets.WithAlpha(ImGuiWidgets.Primary, 0.35f));
                if (!info.IsOdor) ImGui.PushStyleColor(ImGuiCol.Text, ImGuiWidgets.Muted);
                if (ImGui.Selectable(info.Key.ToString() + "##row" + info.Key.Olfactometer + "_" + info.Key.Channel, false, ImGuiSelectableFlags.SpanAllColumns) && info.IsOdor)
                {
                    recorder.Select(info.Key);
                }
                ImGui.TableNextColumn();
                ImGui.TextUnformatted(info.IsOdor ? info.DisplayName : info.DisplayName + " (carrier)");
                ImGui.TableNextColumn();
                ImGui.TextUnformatted(info.DilutionText);
                ImGui.TableNextColumn();
                ImGui.TextUnformatted(info.IsOdor ? info.FlowRate.ToString("0") : "≤" + info.FlowRateCapacity.ToString("0"));
                for (int phase = CalibrationRecorder.EndValvePhase; phase <= CalibrationRecorder.OdorValvePhase; phase++)
                {
                    ImGui.TableNextColumn();
                    if (!info.IsOdor) { ImGui.TextUnformatted("—"); continue; }
                    Status(row.Count[phase], schedule.Repeats, row.Running[phase]);
                }
                if (!info.IsOdor) ImGui.PopStyleColor();
            }
            ImGui.EndTable();
        }

        static void Status(int count, int repeats, bool running)
        {
            if (running)
            {
                ImGuiWidgets.ColoredText(ImGuiWidgets.Warning, "●");
                ImGuiWidgets.Tooltip("Running: " + count + "/" + repeats);
            }
            else if (count > repeats)
            {
                ImGuiWidgets.ColoredText(ImGuiWidgets.Bad, "✓!");
                ImGuiWidgets.Tooltip(count + " valve openings for " + repeats + " repeats: check this odor.");
            }
            else if (count == repeats && repeats > 0)
            {
                ImGuiWidgets.ColoredText(ImGuiWidgets.Good, "✓");
            }
            else if (count > 0)
            {
                ImGuiWidgets.ColoredText(ImGuiWidgets.Warning, "◐");
                ImGuiWidgets.Tooltip(count + "/" + repeats);
            }
            else
            {
                ImGuiWidgets.ColoredText(ImGuiWidgets.Muted, "○");
            }
        }
    }
}

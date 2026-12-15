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
    [Description("Draws an End session button on every frame tick. It stays disabled until the calibration has finished, and emits true once when pressed. Source1 = the frame tick; Source2 = whether the calibration has finished.")]
    public class EndSessionButton
    {
        volatile bool visible;
        [Description("Whether the button is drawn. Map it from the experiment state (for example, true once the experiment starts).")]
        public bool Visible
        {
            get { return visible; }
            set { visible = value; }
        }

        public IObservable<bool> Process<TTick>(IObservable<TTick> frames, IObservable<bool> finished)
        {
            return Observable.Defer(() =>
            {
                var done = false;
                var pressed = false;
                var scopeId = ImGuiWidgets.NewScopeId();
                return Observable.Using(
                    () => finished.Subscribe(value => done |= value),
                    _ => frames.Select(tick =>
                    {
                        ImGuiDpi.Apply();
                        if (!Visible) return false;
                        ImGui.PushID(scopeId);
                        try { return Draw(done, ref pressed); }
                        finally { ImGui.PopID(); }
                    }))
                    .Where(click => click)
                    .Take(1);
            });
        }

        static bool Draw(bool done, ref bool pressed)
        {
            var available = ImGui.GetContentRegionAvail();
            var height = Math.Max(ImGui.GetFrameHeight() * 1.6f, Math.Min(ImGuiDpi.Px(44f), available.Y * 0.35f));
            string label;
            if (pressed) label = "Ending…";
            else if (done) label = "End session";
            else label = "Calibrating…";
            var clicked = false;
            ImGui.BeginDisabled(!done || pressed);
            if (ImGuiWidgets.ColoredButton(label + "##EndSession", done ? ImGuiWidgets.Danger : ImGuiWidgets.Muted, new Vector2(available.X, height)))
            {
                pressed = true;
                clicked = true;
            }
            ImGui.EndDisabled();
            if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
            {
                ImGui.SetTooltip(done
                    ? "Data logging stopped a few seconds after the calibration finished. Ends the session and closes the workflow."
                    : "Available once every odor and repeat has run.");
            }
            return clicked;
        }
    }
}

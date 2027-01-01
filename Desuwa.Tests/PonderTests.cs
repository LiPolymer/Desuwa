using Avalonia;
using Avalonia.Media;
using Desuwa.CorePlugin;
using Desuwa.CorePlugin.Elements.Container;
using Desuwa.CorePlugin.Elements.Shape;
using Desuwa.CorePlugin.Paint;
using Desuwa.CorePlugin.Sources;
using Desuwa.Framework.Scene;
using Desuwa.CorePlugin.Modifiers.Appearance;
using Desuwa.CorePlugin.Modifiers.Hover;
using Desuwa.Framework.Plugins;
using Desuwa.Framework.Ponder;
using Desuwa.Ponder;

namespace Desuwa.Tests;

public sealed class PonderTests {
    static PluginRegistry CreateCoreRegistry() {
        var loader = new PluginLoader();
        loader.Load(new DesuwaFrameworkPlugin());
        loader.Load(new CorePlugin.CorePlugin(TimeProvider.System));
        return loader.Registry;
    }

    [Fact]
    public void CorePlugin_RegistersShadowAndHoverTransformPonders() {
        var registry = CreateCoreRegistry();

        var shadowPonders = registry[typeof(ShadowModifier)].Ponders;
        var hoverPonders = registry[typeof(HoverTransformModifier)].Ponders;

        Assert.Single(shadowPonders);
        Assert.Single(hoverPonders);

        var shadowScene = shadowPonders[0].Build();
        Assert.Equal("阴影", shadowScene.Title);
        Assert.IsType<ShadowModifier>(shadowScene.InitialInspectTarget);
        Assert.Equal(4, shadowScene.Sections.Count);
        Assert.Contains(typeof(HoverTransformModifier), shadowScene.RelatedModels);

        var hoverScene = hoverPonders[0].Build();
        Assert.Equal("悬浮微动与 3D 倾角", hoverScene.Title);
        Assert.IsType<HoverTransformModifier>(hoverScene.InitialInspectTarget);
        Assert.Equal(4, hoverScene.Sections.Count);
        Assert.Contains(typeof(ShadowModifier), hoverScene.RelatedModels);
    }

    [Fact]
    public void GradientLessonSeeksDirectlyToRealToolsAndRetainsOnlyDocumentContent() {
        var registry = CreateCoreRegistry();
        var runner = new PonderRunner(Assert.Single(registry[typeof(ShapeElement)].Ponders));
        ShapeElement Tile() => Assert.IsType<ShapeElement>(runner.InspectTarget);
        Assert.Same(Tile(), runner.Handles!.Target);
        runner.Tick(TimeSpan.FromSeconds(5));
        Assert.Equal(PonderInteractionScope.Fixtures, runner.Interaction!.Scope);
        Assert.Same(Tile().FillModel, Assert.Single(runner.Fixtures).Key.Target);
        runner.ResumeInteraction();
        Assert.Same(Tile().FillModel, runner.Handles!.Target);
        runner.Tick(TimeSpan.FromSeconds(3));
        Assert.Equal(PonderInteractionScope.Gizmos, runner.Interaction!.Scope);
        Tile().FillModel.End = new Vector(.85, .2);
        runner.Tick(TimeSpan.FromSeconds(.1));
        Assert.Empty(runner.Fixtures);
        Assert.Single(runner.Guides);
        runner.Tick(TimeSpan.FromSeconds(.5));
        Assert.IsType<PonderAnchor.GuidePoint>(runner.PointerAnchor);
        runner.SeekToSection(3);
        var stack = Assert.Single(runner.Fixtures).Key;
        Assert.Same(Tile().FillModel, stack.Parent!.Target);
        Assert.Equal("end", stack.FieldId);
        Assert.Empty(runner.Guides);
        Assert.Null(runner.Handles);
        runner.SeekToSection(4);
        var chosen = Tile();
        var serializer = new SceneSerializer(registry);
        chosen.FillModel.Stops.Items[0].Color = Colors.Gold;
        runner.Tick(TimeSpan.FromSeconds(.1));
        Assert.Equal(PonderPlaybackState.Completed, runner.State);
        var data = serializer.Serialize(new SceneDocument(runner.Scene.Root));
        runner.Replay();
        Assert.Empty(runner.Fixtures);
        Assert.IsType<SolidSpec>(Tile().Fill);
        var copy = Assert.IsType<ShapeElement>(Assert.Single(Assert.IsType<ContainerElement>(serializer.Deserialize(data).Root).Children));
        Assert.Equal(Colors.Gold, copy.FillModel.Stops.Items[0].Color);
        Assert.Collection(copy.FillModel.Drivers.Get("end"),
            d => Assert.IsType<PointerDriver>(d), d => Assert.IsType<ScaleDriver>(d),
            d => Assert.IsType<VectorDriver>(d), d => Assert.IsType<SmoothDriver<Vector>>(d));
    }

    [Fact]
    public void SeekingRebuildsAnchorsWithoutMountingSkippedControls() {
        var runner = new PonderRunner(new PonderDefinition("control", "控件", p => {
            var tool = p.Fixture("控件", _ => throw new InvalidOperationException("Do not mount in the runner"));
            var point = PonderAnchor.Tool(tool, "anchor");
            p.Stage(new ContainerElement()).Section("show", s => s.Show(tool).Focus(point).MovePointer(point, 1).Idle(1))
                .Section("move", s => s.Show(tool, PonderDock.Left).Idle(1))
                .Section("hide", s => s.Hide(tool).ClearFocus().LeavePointer().Idle(1));
        }));
        var before = Assert.Single(runner.Fixtures).Key;
        runner.Tick(TimeSpan.FromSeconds(.5));
        Assert.Equal(.5, runner.PointerFraction, 4);
        runner.SeekToSection(1);
        var current = Assert.Single(runner.Fixtures);
        Assert.NotSame(before, current.Key);
        Assert.Equal(PonderDock.Left, current.Value);
        Assert.Same(current.Key, Assert.IsType<PonderAnchor.ToolPoint>(runner.FocusAnchor).Fixture);
        Assert.Equal(1, runner.PointerFraction);
        runner.SeekToSection(2);
        Assert.Null(runner.FocusAnchor);
        Assert.Null(runner.PointerAnchor);
        Assert.Empty(runner.Fixtures);
    }

    [Fact]
    public void PonderBuilder_ValidatesStageAndSections() {
        var missingStage = new PonderDefinition("no-stage", "Missing Stage", static p =>
            p.Section("One", static s => s.Idle(1)));
        Assert.Throws<InvalidOperationException>(() => missingStage.Build());

        var missingSection = new PonderDefinition("no-sec", "Missing Section", static p =>
            p.Stage(new ContainerElement()));
        Assert.Throws<InvalidOperationException>(() => missingSection.Build());
    }

    [Fact]
    public void PonderRunner_AnimatesFieldsFocusTipAndPointerDeterministically() {
        var definition = new PonderDefinition("anim-test", "动画测试", static ponder => {
            var root = new ContainerElement { Name = "Root" };
            var shadow = new ShadowModifier { BlurRadius = 0, OffsetY = 0, Color = Color.FromArgb(0, 0, 0, 0) };
            root.Modifiers.Add(shadow);

            ponder.Stage(root, new Size(400, 300))
                .Inspect(shadow)
                .Section("S1", s => {
                    s.FocusElement(root)
                        .FocusField(shadow, ShadowModifier.BlurRadiusField)
                        .ShowTip("标题", "正文")
                        .Parallel(p => {
                            p.Animate(shadow, ShadowModifier.BlurRadiusField, 0, 20, 1.0, PonderEasing.Linear);
                            p.Animate(shadow, ShadowModifier.ColorField,
                                Color.FromArgb(0, 0, 0, 0),
                                Color.FromArgb(200, 100, 50, 20),
                                1.0,
                                PonderEasing.Linear);
                        })
                        .MovePointer(new Point(0.8, 0.2), 0.5, PonderEasing.Linear)
                        .LeavePointer()
                        .HideTip()
                        .ClearFocus();
                });
        });

        var runner = new PonderRunner(definition);
        var shadow = Assert.IsType<ShadowModifier>(runner.InspectTarget);
        Assert.Equal(runner.Scene.Root, runner.FocusedElement);
        Assert.Equal(ShadowModifier.BlurRadiusField.Id, runner.FocusedField?.FieldId);
        Assert.Equal("标题", runner.Tip?.Title);

        runner.Tick(TimeSpan.FromSeconds(0.5));
        Assert.InRange(shadow.BlurRadius, 9.9, 10.1);
        Assert.InRange(shadow.Color.A, 99, 101);
        Assert.InRange(shadow.Color.R, 49, 51);

        runner.Tick(TimeSpan.FromSeconds(0.5));
        Assert.Equal(20, shadow.BlurRadius, 3);
        Assert.Equal(200, shadow.Color.A);

        // MovePointer half-way from default (0.5, 0.5) toward (0.8, 0.2)
        runner.Tick(TimeSpan.FromSeconds(0.25));
        Assert.NotNull(runner.Pointer);
        Assert.InRange(runner.Pointer!.Value.X, 0.64, 0.66);
        Assert.InRange(runner.Pointer!.Value.Y, 0.34, 0.36);

        // Finish MovePointer + LeavePointer + HideTip + ClearFocus
        runner.Tick(TimeSpan.FromSeconds(0.3));
        Assert.Equal(PonderPlaybackState.Completed, runner.State);
        Assert.Null(runner.Pointer);
        Assert.Null(runner.Tip);
        Assert.Null(runner.FocusedElement);
        Assert.Null(runner.FocusedField);
    }

    [Fact]
    public void PonderRunner_AllowInteraction_HoldAndForcedRestoreOnResume() {
        var definition = new PonderDefinition("interact-test", "交互测试", static ponder => {
            var root = new ContainerElement();
            var shadow = new ShadowModifier { BlurRadius = 10, OffsetY = 4 };
            root.Modifiers.Add(shadow);

            ponder.Stage(root)
                .Inspect(shadow)
                .Section("1. Setup", s => {
                    s.Set(shadow, ShadowModifier.BlurRadiusField, 24)
                        .AllowInteraction(3.0, "试试调整模糊半径", PonderInteractionScope.StageAndInspector);
                })
                .Section("2. Continue", s => {
                    s.Idle(1.0);
                });
        });

        var runner = new PonderRunner(definition);
        Assert.Equal(PonderPlaybackState.Interacting, runner.State);
        var shadowDuringInteract = Assert.IsType<ShadowModifier>(runner.InspectTarget);
        Assert.Equal(24, shadowDuringInteract.BlurRadius);
        Assert.Equal("试试调整模糊半径", runner.Interaction?.Hint);
        Assert.False(runner.Interaction!.IsHeld);

        // User edits sandbox property during AllowInteraction.
        shadowDuringInteract.BlurRadius = 99;
        runner.Tick(TimeSpan.FromSeconds(1.0));
        Assert.Equal(PonderPlaybackState.Interacting, runner.State);
        Assert.InRange(runner.Interaction!.RemainingSeconds, 1.99, 2.01);

        // Active pointer drag pauses countdown without switching state to InteractionHeld.
        runner.IsUserInteracting = true;
        runner.Tick(TimeSpan.FromSeconds(2.5));
        Assert.Equal(PonderPlaybackState.Interacting, runner.State);
        Assert.InRange(runner.Interaction!.RemainingSeconds, 1.99, 2.01);
        runner.IsUserInteracting = false;

        // Hold freezes countdown.
        runner.HoldInteraction();
        Assert.Equal(PonderPlaybackState.InteractionHeld, runner.State);
        Assert.True(runner.Interaction!.IsHeld);
        runner.Tick(TimeSpan.FromSeconds(5.0));
        Assert.Equal(PonderPlaybackState.InteractionHeld, runner.State);
        Assert.InRange(runner.Interaction!.RemainingSeconds, 1.99, 2.01);

        // Resume MUST rebuild sandbox and restore scripted value (24, not user's 99).
        int rebuildCount = 0;
        runner.SceneRebuilt += _ => rebuildCount++;
        runner.ResumeInteraction();

        Assert.Equal(1, rebuildCount);
        Assert.Equal(PonderPlaybackState.Playing, runner.State);
        Assert.Null(runner.Interaction);
        Assert.Equal(1, runner.SectionIndex);
        var restoredShadow = Assert.IsType<ShadowModifier>(runner.InspectTarget);
        Assert.Equal(24, restoredShadow.BlurRadius);
    }

    [Fact]
    public void PonderRunner_AllowInteraction_AutoRestoresWhenCountdownExpires() {
        var definition = new PonderDefinition("countdown-restore", "倒计时还原", static ponder => {
            var root = new ContainerElement();
            var shadow = new ShadowModifier { BlurRadius = 5 };
            root.Modifiers.Add(shadow);

            ponder.Stage(root)
                .Inspect(shadow)
                .Section("S1", s => {
                    s.Animate(shadow, ShadowModifier.BlurRadiusField, 5, 30, 1.0, PonderEasing.Linear)
                        .AllowInteraction(2.0, "调整试试").Idle(1);
                });
        });

        var runner = new PonderRunner(definition);
        runner.Tick(TimeSpan.FromSeconds(1.0));
        Assert.Equal(PonderPlaybackState.Interacting, runner.State);
        var shadow = Assert.IsType<ShadowModifier>(runner.InspectTarget);
        Assert.Equal(30, shadow.BlurRadius);

        // Mutate during interaction and let countdown expire.
        shadow.BlurRadius = 123;
        runner.Tick(TimeSpan.FromSeconds(2.5));

        Assert.Equal(PonderPlaybackState.Playing, runner.State);
        Assert.Null(runner.Interaction);
        var restored = Assert.IsType<ShadowModifier>(runner.InspectTarget);
        Assert.Equal(30, restored.BlurRadius);
    }

    [Fact]
    public void NestedParallelPlaybackAndSeekAgreeIncludingInstantStepsAndPointer() {
        var runner = new PonderRunner(new PonderDefinition("nested", "并行", p => {
            var root = new ContainerElement { Name = "A" };
            var shadow = new ShadowModifier();
            root.Modifiers.Add(shadow);
            p.Stage(root).Inspect(shadow)
                .Section("first", s => s.Parallel(a => a.Idle(2).Parallel(b => b
                    .Animate(shadow, ShadowModifier.BlurRadiusField, 0, 40, 1, PonderEasing.Linear)
                    .Do(() => root.Name += "B")
                    .Set(shadow, ShadowModifier.BlurRadiusField, 5)
                    .MovePointer(new Point(1, 0), 1, PonderEasing.Linear)
                    .ShowTip("标题", "说明"))))
                .Section("second", s => s.Idle(1));
        }));
        runner.Tick(TimeSpan.FromSeconds(.5));
        Assert.Equal(20, ((ShadowModifier)runner.InspectTarget!).BlurRadius);
        Assert.Equal(new Point(.75, .25), runner.Pointer);
        runner.Tick(TimeSpan.FromSeconds(1.5));
        void AssertEnd() {
            Assert.Equal("AB", runner.Scene.Root.Name);
            Assert.Equal(40, ((ShadowModifier)runner.InspectTarget!).BlurRadius);
            Assert.Equal(new Point(1, 0), runner.Pointer);
            Assert.Equal("标题", runner.Tip?.Title);
        }
        AssertEnd();
        runner.SeekToSection(1);
        AssertEnd();
        Assert.Throws<InvalidOperationException>(() => new PonderScript().Parallel(a =>
            a.Parallel(b => b.AllowInteraction(2, "试试"))));
    }

    [Fact]
    public void ActionFollowsFocusedParallelTrackAndUsesDisplayUnits() {
        var runner = new PonderRunner(new PonderDefinition("label", "操作标签", p => {
            var model = new TransformModifier();
            var root = new ContainerElement();
            root.Modifiers.Add(model);
            p.Stage(root).Inspect(model).Section("演示", s => s.FocusField(model, TransformModifier.RotationXYField)
                .Parallel(t => t.Animate(model, TransformModifier.RotationXYField, default, new Vector(0, 48), 1)
                    .Animate(model, TransformModifier.RotationField, 0, 90, 2))
                .Animate(model, TransformModifier.RotationXYField, new Vector(0, 48), default, 1, label: "复位")
                .FocusField(model, TransformModifier.PerspectiveField)
                .Set(model, TransformModifier.PerspectiveField, .65).Idle(1));
        }));
        runner.Tick(TimeSpan.FromSeconds(.25));
        Assert.Equal("旋转 XY · Y　0° → 48°", runner.FieldAction!.Caption);
        runner.Pause();
        runner.Tick(TimeSpan.FromSeconds(1));
        Assert.Equal(.25, runner.FieldAction.Progress);
        runner.Play();
        runner.Tick(TimeSpan.FromSeconds(1));
        Assert.Equal(1d, runner.FieldAction.Progress);
        runner.Tick(TimeSpan.FromSeconds(1));
        Assert.Equal("复位　48° → 0°", runner.FieldAction.Caption);
        runner.Tick(TimeSpan.FromSeconds(1));
        Assert.Equal("透视强度　65%", runner.FieldAction.Caption);
        Assert.Null(runner.FieldAction.Progress);
        runner.Replay();
        Assert.Null(runner.FieldAction);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void FinalCountdownKeepsLearnerChangesUntilReplay(bool skip) {
        var runner = new PonderRunner(new PonderDefinition("last", "倒计时", p =>
            p.Stage(new ContainerElement { Name = "Original" }).Section("练习", s => s.AllowInteraction(2, "Try"))));
        var root = runner.Scene.Root;
        root.Name = "Edited";
        if (skip) runner.ResumeInteraction();
        else runner.Tick(TimeSpan.FromSeconds(3));
        Assert.Equal(PonderPlaybackState.Completed, runner.State);
        Assert.Same(root, runner.Scene.Root);
        Assert.Equal("Edited", root.Name);
        runner.Replay();
        Assert.Equal("Original", runner.Scene.Root.Name);
    }

    [Fact]
    public void GoalWaitsForReleaseThenKeepsLearnersFinalPoseAndAllowsSkip() {
        var registry = CreateCoreRegistry();
        var runner = new PonderRunner(Assert.Single(registry[typeof(TransformModifier)].Ponders));
        int successes = 0;
        runner.GoalReached += () => successes++;
        runner.SeekToSection(3);
        var model = Assert.IsType<TransformModifier>(runner.InspectTarget);
        runner.Tick(TimeSpan.FromMinutes(5));
        Assert.Equal(PonderPlaybackState.Interacting, runner.State);
        runner.IsUserInteracting = true;
        model.RotationXY = new Vector(-10, 45);
        runner.Tick(TimeSpan.FromSeconds(1));
        Assert.Equal(0, successes);
        Assert.Equal(PonderPlaybackState.Interacting, runner.State);
        runner.IsUserInteracting = false;
        runner.Tick(TimeSpan.FromSeconds(.1));
        Assert.Equal(PonderPlaybackState.Completed, runner.State);
        Assert.Same(model, runner.InspectTarget);
        Assert.Equal(new Vector(-10, 45), model.RotationXY);
        Assert.Equal(1, successes);
        runner.SeekToSection(3);
        var skipped = Assert.IsType<TransformModifier>(runner.InspectTarget);
        skipped.RotationXY = new Vector(0, 35);
        runner.ResumeInteraction();
        Assert.Equal(PonderPlaybackState.Completed, runner.State);
        Assert.Same(skipped, runner.InspectTarget);
        Assert.Equal(new Vector(0, 35), skipped.RotationXY);
        Assert.Equal(1, successes);
    }

    [Fact]
    public void PonderRunner_SeekToSectionAndReplay_FastForwardCleanly() {
        var definition = new PonderDefinition("seek-test", "跳段测试", static ponder => {
            var root = new ContainerElement();
            var shadow = new ShadowModifier { BlurRadius = 0, OffsetY = 0 };
            root.Modifiers.Add(shadow);

            ponder.Stage(root)
                .Inspect(shadow)
                .Section("S1", s => s.Animate(shadow, ShadowModifier.BlurRadiusField, 0, 20, 1.0))
                .Section("S2", s => s.Animate(shadow, ShadowModifier.OffsetYField, 0, 14, 1.0));
        });

        var runner = new PonderRunner(definition);
        runner.SeekToSection(1);
        Assert.Equal(1, runner.SectionIndex);
        var shadowAtS2 = Assert.IsType<ShadowModifier>(runner.InspectTarget);
        Assert.Equal(20, shadowAtS2.BlurRadius);
        Assert.Equal(0, shadowAtS2.OffsetY);

        runner.Tick(TimeSpan.FromSeconds(1.0));
        Assert.Equal(14, shadowAtS2.OffsetY);

        runner.Replay();
        Assert.Equal(0, runner.SectionIndex);
        var shadowAtStart = Assert.IsType<ShadowModifier>(runner.InspectTarget);
        Assert.Equal(0, shadowAtStart.BlurRadius);
        Assert.Equal(0, shadowAtStart.OffsetY);
    }
}

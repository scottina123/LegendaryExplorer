using System;
using System.Linq;
using System.Threading;
using System.Windows;
using LegendaryExplorer.UserControls.ExportLoaderControls.ScriptEditor.NodeView;
using LegendaryExplorerCore.Packages;
using LegendaryExplorerCore.UnrealScript;
using LegendaryExplorerCore.UnrealScript.Compiling.Errors;
using LegendaryExplorerCore.UnrealScript.Language.Tree;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace LegendaryExplorer.Tests.UserControls.ScriptEditor;

[TestClass]
public class ScriptNodeGraphTests
{
    private static ASTNode ParseOutline(string source, string kind = "Function")
    {
        var log = new MessageLog();
        (ASTNode ast, _) = UnrealScriptCompiler.CompileOutlineAST(source, kind, log, MEGame.LE3);
        Assert.IsNotNull(ast, $"Outline parse failed: {string.Join("; ", log.Content)}");
        return ast;
    }

    [TestMethod]
    public void FunctionWithLocalsIfElseAndReturnProjectsAndRegeneratesCleanly()
    {
        const string source =
@"public function bool CheckHealth(int MinHealth)
{
    local int Current;
    Current = GetHealth();
    if (Current < MinHealth)
    {
        LogInternal(""Low health"");
        return false;
    }
    else
    {
        Heal(10);
    }
    return true;
}";

        ASTNode ast = ParseOutline(source, "Function");
        var vm = new ScriptNodeGraphViewModel();
        vm.LoadFromAst(ast, source);

        Assert.IsTrue(vm.IsSupported);
        Assert.IsNotNull(vm.EntryNode);
        Assert.HasCount(1, vm.EntryNode.Locals);
        Assert.AreEqual("local int Current;", vm.EntryNode.Locals[0].Declaration);

        // Entry -> SetVariable -> Branch -> (Call -> Return | Call) -> Return
        ScriptVisualNode setNode = vm.EntryNode.PrimaryOutPin.Target;
        Assert.IsNotNull(setNode);
        Assert.AreEqual(ScriptNodeKind.SetVariable, setNode.Kind);
        Assert.AreEqual("Current", setNode.PrimaryText);
        Assert.AreEqual("GetHealth()", setNode.SecondaryText);

        ScriptVisualNode branchNode = setNode.PrimaryOutPin.Target;
        Assert.IsNotNull(branchNode);
        Assert.AreEqual(ScriptNodeKind.Branch, branchNode.Kind);
        Assert.AreEqual("Current < MinHealth", branchNode.PrimaryText);

        string generated = vm.EmitBodyCode();
        Assert.Contains("local int Current;", generated);
        Assert.Contains("Current = GetHealth();", generated);
        Assert.Contains("if (Current < MinHealth)", generated);
        Assert.Contains("return false;", generated);
        Assert.Contains("Heal(10);", generated);
        Assert.Contains("return true;", generated);
    }

    [TestMethod]
    public void LoopsAndSwitchStatementsProjectAndRegenerateCleanly()
    {
        const string source =
@"public function RunDemo(int Mode)
{
    local int i;
    for (i = 0; i < 5; i++)
    {
        TickStep(i);
    }
    switch (Mode)
    {
        case 1:
            DoOne();
            break;
        default:
            DoOther();
            break;
    }
    while (bActive)
    {
        Wait();
    }
}";

        ASTNode ast = ParseOutline(source, "Function");
        var vm = new ScriptNodeGraphViewModel();
        vm.LoadFromAst(ast, source);

        Assert.IsTrue(vm.IsSupported);
        ScriptVisualNode forNode = vm.EntryNode.PrimaryOutPin.Target;
        Assert.AreEqual(ScriptNodeKind.ForLoop, forNode.Kind);
        Assert.AreEqual("i = 0", forNode.SecondaryText);
        Assert.AreEqual("i < 5", forNode.PrimaryText);
        Assert.AreEqual("i++", forNode.TertiaryText);

        ScriptVisualNode switchNode = forNode.FindOutputPin(ScriptPinKind.LoopCompletedOut).Target;
        Assert.AreEqual(ScriptNodeKind.Switch, switchNode.Kind);
        Assert.AreEqual("Mode", switchNode.PrimaryText);
        Assert.IsTrue(switchNode.OutputPins.Any(p => p.IsSwitchCase && p.CaseValue == "1"));

        ScriptVisualNode whileNode = switchNode.FindOutputPin(ScriptPinKind.SwitchAfterOut).Target;
        Assert.AreEqual(ScriptNodeKind.WhileLoop, whileNode.Kind);

        string generated = vm.EmitBodyCode();
        Assert.Contains("for (i = 0; i < 5; i++)", generated);
        Assert.Contains("TickStep(i);", generated);
        Assert.Contains("switch (Mode)", generated);
        Assert.Contains("case 1:", generated);
        Assert.Contains("DoOne();", generated);
        Assert.Contains("default:", generated);
        Assert.Contains("while (bActive)", generated);
    }

    [TestMethod]
    public void AddingEditingWiringBreakingBypassingAndLocalsGenerateValidScript()
    {
        const string source =
@"public function TestEdit()
{
    FirstCall();
}";

        ASTNode ast = ParseOutline(source, "Function");
        var vm = new ScriptNodeGraphViewModel();
        string lastGeneratedFull = null;
        vm.ScriptSourceGenerated += (_, updated) => lastGeneratedFull = updated;

        vm.LoadFromAst(ast, source);

        // Add local variable on Entry
        vm.AddLocalVariable("local int Score;");
        Assert.IsNotNull(lastGeneratedFull);
        Assert.Contains("local int Score;", lastGeneratedFull);

        // Append SetVariable node after FirstCall
        ScriptVisualNode firstCall = vm.EntryNode.PrimaryOutPin.Target;
        ScriptVisualNode setNode = vm.AppendNode(ScriptNodeKind.SetVariable, firstCall);
        setNode.PrimaryText = "Score";
        setNode.SecondaryText = "42";
        Assert.Contains("Score = 42;", lastGeneratedFull);

        // Insert a Branch node directly on the wire between FirstCall and SetVariable
        ScriptConnection wire = vm.Connections.Single(c => c.Source == firstCall.PrimaryOutPin && c.Target == setNode.InputPin);
        ScriptVisualNode branch = vm.InsertNodeOnWire(wire, ScriptNodeKind.Branch);
        branch.PrimaryText = "Score == 0";
        Assert.Contains("if (Score == 0)", lastGeneratedFull);

        // Cycle check: cannot wire setNode back into firstCall
        Assert.IsFalse(vm.Connect(setNode.PrimaryOutPin, firstCall.InputPin));

        // Add a Switch node with a dynamic extra Case pin
        ScriptVisualNode sw = vm.AppendNode(ScriptNodeKind.Switch, setNode);
        sw.PrimaryText = "Score";
        ScriptPin case2 = vm.AddSwitchCase(sw, "42");
        ScriptVisualNode callInCase = vm.AddNode(ScriptNodeKind.Call, attachFromPin: case2);
        callInCase.PrimaryText = "Celebrate()";
        Assert.Contains("case 42:", lastGeneratedFull);
        Assert.Contains("Celebrate();", lastGeneratedFull);

        // Break connection into sw -> sw and its child become detached
        ScriptConnection wireToSw = vm.Connections.Single(c => c.Target == sw.InputPin);
        Assert.IsTrue(vm.BreakConnection(wireToSw));
        Assert.IsTrue(sw.IsDetached);
        Assert.AreEqual(2, vm.DetachedNodeCount);

        // Bypass & delete branch: firstCall reconnects directly to setNode
        Assert.IsTrue(vm.DeleteNode(branch, bypass: true));
        Assert.AreSame(setNode, firstCall.PrimaryOutPin.Target);
    }

    [TestMethod]
    public void ClassExportSwitchesTargetsAndSplicesOnlyEditedFunctionBody()
    {
        const string classSource =
@"Class TestActor extends Actor;

public function FirstFunc()
{
    Alpha();
}

public function SecondFunc()
{
    Beta();
}";

        ASTNode ast = ParseOutline(classSource, "Class");
        var vm = new ScriptNodeGraphViewModel();
        string lastFull = null;
        vm.ScriptSourceGenerated += (_, s) => lastFull = s;

        vm.LoadFromAst(ast, classSource);

        Assert.IsTrue(vm.IsSupported);
        // Class now exposes: Declarations, DefaultProperties, FirstFunc, SecondFunc
        Assert.HasCount(4, vm.Targets);
        Assert.IsTrue(vm.HasMultipleTargets);

        // Switch to FirstFunc and add a Call node
        vm.SelectedTarget = vm.Targets.Single(t => t.DisplayName == "Function: FirstFunc()");
        ScriptVisualNode added = vm.AppendNode(ScriptNodeKind.Call);
        added.PrimaryText = "Gamma()";

        Assert.IsNotNull(lastFull);
        Assert.Contains("Class TestActor extends Actor;", lastFull);
        Assert.Contains("Alpha();", lastFull);
        Assert.Contains("Gamma();", lastFull);
        Assert.Contains("public function SecondFunc()", lastFull);
        Assert.Contains("Beta();", lastFull);

        // Switch to SecondFunc and verify its sibling brace indices stayed accurate!
        vm.SelectedTarget = vm.Targets.Single(t => t.DisplayName == "Function: SecondFunc()");
        ScriptVisualNode betaNode = vm.EntryNode.PrimaryOutPin.Target;
        Assert.IsNotNull(betaNode);
        Assert.AreEqual("Beta()", betaNode.PrimaryText);

        ScriptVisualNode addedToSecond = vm.AppendNode(ScriptNodeKind.Call);
        addedToSecond.PrimaryText = "Delta()";
        Assert.Contains("Gamma();", lastFull);
        Assert.Contains("Delta();", lastFull);
    }

    [TestMethod]
    public void ClassDeclarationsAndDefaultPropertiesEditViaNodesAndSpliceSafely()
    {
        const string classSource =
@"Class WeaponMod extends Actor;

const MAX_LEVEL = 5;
enum EModType
{
    MT_Damage,
    MT_Ammo,
};
var() config int BonusDamage;

public function ApplyMod()
{
    DoApply();
}";

        ASTNode ast = ParseOutline(classSource, "Class");
        var vm = new ScriptNodeGraphViewModel();
        string lastFull = null;
        vm.ScriptSourceGenerated += (_, s) => lastFull = s;

        vm.LoadFromAst(ast, classSource);

        // First target is Class Declarations
        Assert.IsTrue(vm.IsClassDeclarationsTarget);
        Assert.IsTrue(vm.Nodes.Any(n => n.IsConstDecl && n.PrimaryText == "MAX_LEVEL"));
        Assert.IsTrue(vm.Nodes.Any(n => n.IsEnumDecl && n.PrimaryText == "EModType"));
        Assert.IsTrue(vm.Nodes.Any(n => n.IsVarDecl && n.PrimaryText == "BonusDamage"));

        // Add a new enum value to EModType
        ScriptVisualNode enumNode = vm.Nodes.Single(n => n.IsEnumDecl);
        vm.AddEnumValue(enumNode, "MT_Cooling");
        Assert.Contains("MT_Cooling,", lastFull);

        // Add a new class variable declaration via Node View
        ScriptVisualNode newVar = vm.AppendNode(ScriptNodeKind.VarDecl);
        newVar.SecondaryText = "var()";
        newVar.TertiaryText = "float";
        newVar.PrimaryText = "CooldownScale";
        Assert.Contains("var() float CooldownScale;", lastFull);
        // Existing function must remain untouched!
        Assert.Contains("public function ApplyMod()", lastFull);
        Assert.Contains("DoApply();", lastFull);

        // Switch to DefaultProperties target (class didn't have one yet — adding a property appends defaultproperties { ... })
        vm.SelectedTarget = vm.Targets.Single(t => t.Kind == ScriptTargetKind.DefaultProperties);
        Assert.IsTrue(vm.IsDefaultsTarget);

        ScriptVisualNode prop = vm.AppendNode(ScriptNodeKind.PropertyAssign);
        prop.PrimaryText = "BonusDamage";
        prop.SecondaryText = "25";

        ScriptVisualNode sub = vm.AppendNode(ScriptNodeKind.Subobject);
        sub.SecondaryText = "StaticMeshComponent";
        sub.PrimaryText = "ModMesh";
        ScriptVisualNode subProp = vm.AddNode(ScriptNodeKind.PropertyAssign, attachFromPin: sub.FindOutputPin(ScriptPinKind.SubobjectPropsOut));
        subProp.PrimaryText = "HiddenGame";
        subProp.SecondaryText = "false";

        Assert.Contains("defaultproperties", lastFull);
        Assert.Contains("BonusDamage = 25", lastFull);
        Assert.Contains("Begin Object Class=StaticMeshComponent Name=ModMesh", lastFull);
        Assert.Contains("HiddenGame = false", lastFull);
        Assert.Contains("End Object", lastFull);
    }

    [TestMethod]
    public void StandaloneDefaultsStructEnumVarAndConstExportsWorkInNodeView()
    {
        // 1. Standalone DefaultPropertiesBlock (normal export properties { ... })
        const string propsSource =
@"properties
{
    MaxHealth = 150
    Begin Template Class=SFXWeapon Name=DefaultWeapon
        Ammo = 30
    End Template
}";
        var defaultsAst = new DefaultPropertiesBlock { IsNormalExport = true };
        var vm = new ScriptNodeGraphViewModel();
        string updated = null;
        vm.ScriptSourceGenerated += (_, s) => updated = s;
        vm.LoadFromAst(defaultsAst, propsSource);

        Assert.IsTrue(vm.IsDefaultsTarget);
        ScriptVisualNode p1 = vm.EntryNode.PrimaryOutPin.Target;
        Assert.AreEqual(ScriptNodeKind.PropertyAssign, p1.Kind);
        Assert.AreEqual("MaxHealth", p1.PrimaryText);
        Assert.AreEqual("150", p1.SecondaryText);

        ScriptVisualNode sub = p1.PrimaryOutPin.Target;
        Assert.AreEqual(ScriptNodeKind.Subobject, sub.Kind);
        Assert.IsTrue(sub.IsTemplate);
        Assert.AreEqual("SFXWeapon", sub.SecondaryText);
        Assert.AreEqual("DefaultWeapon", sub.PrimaryText);

        p1.SecondaryText = "200";
        Assert.Contains("MaxHealth = 200", updated);
        Assert.Contains("Begin Template Class=SFXWeapon Name=DefaultWeapon", updated);

        // 2. Standalone Struct export with member var + structdefaultproperties
        const string structSource =
@"struct FDamageInfo
{
    var float Amount;
    structdefaultproperties
    {
        Amount = 10.0
    }
};";
        ASTNode structAst = ParseOutline(structSource, "ScriptStruct");
        vm.LoadFromAst(structAst, structSource);
        Assert.IsTrue(vm.IsStandaloneStructTarget);
        ScriptVisualNode newMember = vm.AppendNode(ScriptNodeKind.VarDecl);
        newMember.SecondaryText = "var";
        newMember.TertiaryText = "bool";
        newMember.PrimaryText = "bCritical";
        Assert.Contains("var bool bCritical;", updated);

        ScriptVisualNode newDef = vm.AppendNode(ScriptNodeKind.PropertyAssign);
        newDef.PrimaryText = "bCritical";
        newDef.SecondaryText = "true";
        Assert.Contains("structdefaultproperties", updated);
        Assert.Contains("bCritical = true", updated);

        // 3. Standalone Enumeration export
        const string enumSource =
@"enum EAlertState
{
    AS_Calm,
    AS_Alert,
};";
        ASTNode enumAst = ParseOutline(enumSource, "Enum");
        vm.LoadFromAst(enumAst, enumSource);
        vm.AddEnumValue(vm.EntryNode, "AS_Combat");
        Assert.Contains("AS_Combat,", updated);

        // 4. Standalone Const export
        const string constSource = "const VERSION = 3;";
        ASTNode constAst = ParseOutline(constSource, "Const");
        vm.LoadFromAst(constAst, constSource);
        vm.EntryNode.SecondaryText = "4";
        Assert.AreEqual("const VERSION = 4;", updated);

        // 5. Standalone VariableDeclaration export
        const string varSource = "var() int Health;";
        ASTNode varAst = ParseOutline(varSource, "IntProperty");
        vm.LoadFromAst(varAst, varSource);
        vm.EntryNode.PrimaryText = "MaxHealth";
        Assert.Contains("MaxHealth;", updated);
    }

    [TestMethod]
    public void ScriptNodeViewInstantiatesAndBindsWithoutXamlErrors()
    {
        Exception threadException = null;
        var thread = new Thread(() =>
        {
            try
            {
                const string source =
@"public function Sample(int X)
{
    if (X > 0)
    {
        DoWork(X);
    }
    return;
}";
                ASTNode ast = ParseOutline(source, "Function");
                var vm = new ScriptNodeGraphViewModel();
                vm.LoadFromAst(ast, source);

                var view = new ScriptNodeView
                {
                    DataContext = vm
                };
                view.Measure(new Size(1100, 720));
                view.Arrange(new Rect(0, 0, 1100, 720));

                Assert.AreSame(vm, view.DataContext);
            }
            catch (Exception ex)
            {
                threadException = ex;
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();

        Assert.IsNull(threadException, $"ScriptNodeView failed to instantiate/layout: {threadException}");
    }
}

using System.Text.RegularExpressions;

struct Vector3
{
    public float x, y, z;
    public Vector3(float x, float y, float z) { this.x = x; this.y = y; this.z = z; }
    public static Vector3 operator -(Vector3 a, Vector3 b) => new(a.x-b.x, a.y-b.y, a.z-b.z);
    public float sqrMagnitude => x*x+y*y+z*z;
    public static Vector3 zero => new();
}
struct Bounds { public Vector3 center; }
sealed class GameObject { public bool activeInHierarchy = true; }
sealed class Rigidbody { public bool isKinematic; }
sealed class Transform
{
    public string name, kind;
    public Transform parent;
    public Vector3 centre;
    public GameObject gameObject = new();
    public Rigidbody body = new();
    public bool boundsValid = true;
    public Transform(string name, string kind, float x=0, float z=0)
    { this.name=name; this.kind=kind; centre=new(x, .3f, z); }
    public T GetComponent<T>() where T:class => body as T;
    public bool IsChildOf(Transform target) => this == target || parent != null && parent.IsChildOf(target);
}
sealed class RobotTaskRunner { public Transform transform = new("Drone", "drone"); }
sealed class Shape { public Transform root; }
struct Ray { public float x, y; public Ray(float x, float y) { this.x=x; this.y=y; } }
struct RaycastHit { public Vector3 point; }
static class Mathf { public static float Sqrt(float value) => MathF.Sqrt(value); }
sealed class CapturedView
{
    public bool HasSelectionRegion = true;
    public Vector3 SelectionRegionCenter;
    public float Radius = 1.3613f;
    public int PixelRayCalls;
    public Ray ViewportPointToRay(float x, float y) { PixelRayCalls++; return new(x,y); }
    public bool IsInsideSelectionRegion(float x, float y) => x>=0 && x<=1000 && y>=0 && y<=1000;
    public bool IsTargetInsideSelectionRegion(Transform target)
    {
        if (!HasSelectionRegion) return true;
        if (target == null) return false;
        Vector3 d = target.centre - SelectionRegionCenter; d.y=0;
        return d.sqrMagnitude <= Radius*Radius;
    }
}
sealed class VisionCommandResult
{
    public bool canExecute, needsClarification;
    public string objectLabel="", destinationLabel="", question="", reason="";
    public float objectX, objectY;
}
partial class Harness
{
    const float CoordinateScale = 1000f;
    readonly List<Transform> toys = new();
    readonly HashSet<Transform> held = new(), correctionRejectedSources = new(), rejectedTargets = new();
    readonly List<string> log = new();
    readonly Dictionary<string,Transform> boxes = new();
    RobotTaskRunner robotMove = new();
    Transform pinnedSource, pinnedDestination;
    CapturedView pinnedSourceRegionView;
    bool hasPinnedSourceRegionView;
    Vector3 pinnedDestinationPoint;
    string objectLabel="", destinationLabel="", PendingOriginalCommand="Put the brown bear into box four.";
    bool ExecuteBestRegionCandidateOnMiss=true;
    static int passed, failed;

    IEnumerable<Shape> SceneToys() => toys.Select(t=>new Shape {root=t});
    bool IsHeld(Transform target) => held.Contains(target);
    bool TryShapeBounds(Shape shape, out Bounds bounds) { bounds = new() {center=shape.root.centre}; return shape.root.boundsValid; }
    bool NamesToy(string text, Transform toy) => Regex.IsMatch(text ?? "", @"\b"+(toy.kind=="bear"?"(?:bear|teddy)":Regex.Escape(toy.kind))+@"s?\b", RegexOptions.IgnoreCase);
    static string ShortText(string value,int max) => value.Length<=max?value:value[..max];
    void LogInteraction(string name,string detail) => log.Add(name+": "+detail);
    bool TryToyAlong(Ray ray,out Transform toy) { toy=null; return false; }
    Transform NumberedBox(string label) => boxes.TryGetValue(label ?? "", out Transform box)?box:null;
    bool TryBoxFloor(Transform target,Transform ignore,out RaycastHit hit) { hit=new() {point=target.centre}; return target!=null; }
    string FriendlyName(Transform target) => target.name;
    static CapturedView Region() => new() {SelectionRegionCenter=new(.178716f,.03f,-.139459f)};
    static Transform Teddy4() => new("Teddy (4)","bear",.1082732f,-.53783244f);
    static void Require(bool condition,string message) { if(!condition) throw new Exception(message); }
    static void Check(string name,Action test)
    { try {test();passed++;Console.WriteLine("PASS "+name);}catch(Exception e){failed++;Console.WriteLine("FAIL "+name+": "+e.Message);} }

    static int Main()
    {
        foreach(float value in new[]{0f,float.NaN,1001f})
            Check("confirmed Teddy4 ignores unused model pixel "+value,()=>
            {
                var h=new Harness(); var view=Region();
                Require(h.SourceSelectionInsideRegion(view,Teddy4(),value,value),"physical confirmed source rejected");
                Require(view.PixelRayCalls==0,"unused pixel unexpectedly raycast");
            });
        Check("outside confirmed physical source rejected even plausible modelpixel",()=>
        {var h=new Harness();Require(!h.SourceSelectionInsideRegion(Region(),new("Teddy (1)","bear",-1.887f,-1.521f),500,500),"outside pin passed");});
        Check("unresolved NaN source point is not verified",()=>
        {var h=new Harness();Require(!h.SourceSelectionInsideRegion(Region(),null,float.NaN,float.NaN),"unverified point passed");});
        Check("no-region legacy selection is not constrained by floor region",()=>
        {var h=new Harness();Require(h.SourceSelectionInsideRegion(new(){HasSelectionRegion=false},null,float.NaN,float.NaN),"legacy blocked");});
        foreach(string text in new[]{"Yes.","no","Continue"," go ahead! ","是的","不对"})
        {
            string copy=text;
            Check("bare reply blocked without pending context: "+copy,()=>Require(IsUnscopedConfirmation(copy,false),"unscoped reply allowed"));
            Check("same reply allowed with pending context: "+copy,()=>Require(!IsUnscopedConfirmation(copy,true),"pending reply blocked"));
        }
        foreach(string text in new[]{"Put the brown bear into box four.","Yes, the brown bear", "No, box four", "", "continue moving the bear"})
            Check("full descriptive utterance remains processable: "+text,()=>Require(!IsUnscopedConfirmation(text,false),"descriptive command blocked"));

        Check("fallback prefers requested category over closer foreground Robot",()=>
        {
            var h=new Harness();var bear=Teddy4();var robot=new Transform("Robot (9)","robot",.1787f,-.1394f);h.toys.AddRange(new[]{robot,bear});
            Require(h.TryRegionExecutionFallback(Region(),"brown bear",null,out var target,out var reason)&&target==bear,"category preference lost");
            Require(reason.Contains("Uncertain")&&reason.Contains("not identify a verified"),"estimate incorrectly marked verified");
            Require(h.log.Any(l=>l.StartsWith("region_execution_fallback:")),"estimate not logged");
        });
        Check("fallback among same category uses nearest circle footprint",()=>
        {var h=new Harness();var near=Teddy4();h.toys.AddRange(new[]{new("Teddy far","bear",.9f,.2f),near});Require(h.TryRegionExecutionFallback(Region(),"bear",null,out var t,out _)&&t==near,"nearest same kind not selected");});
        Check("unknown description still executes an eligible in-region toy",()=>
        {var h=new Harness();var toy=Teddy4();h.toys.Add(toy);Require(h.TryRegionExecutionFallback(Region(),"unclear one",null,out var t,out _)&&t==toy,"unclear miss not executable");});
        Check("null description still executes eligible toy",()=>
        {var h=new Harness();h.toys.Add(Teddy4());Require(h.TryRegionExecutionFallback(Region(),null,null,out _,out _),"null description blocked");});
        foreach(string invalid in new[]{"excluded","rejected","correction-rejected","held","kinematic","no-body","outside","inactive","no-bounds","drone"})
        {
            string mode=invalid;
            Check("fallback excludes invalid candidate: "+mode,()=>
            {
                var h=new Harness();var invalidToy=Teddy4();var valid=new Transform("Plate valid","plate",.8f,-.1f);Transform exclude=null;
                switch(mode)
                {
                    case "excluded":exclude=invalidToy;break;
                    case "rejected":h.rejectedTargets.Add(invalidToy);break;
                    case "correction-rejected":h.correctionRejectedSources.Add(invalidToy);break;
                    case "held":h.held.Add(invalidToy);break;
                    case "kinematic":invalidToy.body.isKinematic=true;break;
                    case "no-body":invalidToy.body=null;break;
                    case "outside":invalidToy.centre=new(-1.887f,.3f,-1.521f);break;
                    case "inactive":invalidToy.gameObject.activeInHierarchy=false;break;
                    case "no-bounds":invalidToy.boundsValid=false;break;
                    case "drone":invalidToy.parent=h.robotMove.transform;break;
                }
                h.toys.AddRange(new[]{invalidToy,valid});
                Require(h.TryRegionExecutionFallback(Region(),"bear",exclude,out var t,out _)&&t==valid,"invalid toy selected");
            });
        }
        Check("fallback never invents target outside active region",()=>
        {var h=new Harness();h.toys.Add(new("Outside","bear",100,100));Require(!h.TryRegionExecutionFallback(Region(),"bear",null,out _,out _),"invented region candidate");});
        Check("fallback requires actual active pointing region",()=>
        {var h=new Harness();h.toys.Add(Teddy4());Require(!h.TryRegionExecutionFallback(new(){HasSelectionRegion=false},"bear",null,out _,out _),"no-region fallback selected");});
        Check("fallback empty pool returns no physical target",()=>
        {var h=new Harness();Require(!h.TryRegionExecutionFallback(Region(),"bear",null,out _,out _),"empty pool fabricated target");});
        Check("model miss prepares real source and preserves pinned original box4 over model box2",()=>
        {
            var h=new Harness();var teddy=Teddy4();var box4=new Transform("Grid_Unit_04","box");h.toys.Add(teddy);h.pinnedDestination=box4;h.boxes["box 2"]=new("Grid_Unit_02","box");
            var result=new VisionCommandResult{canExecute=false,needsClarification=true,objectLabel="brown bear",destinationLabel="box 2"};var view=Region();
            Require(h.TryPrepareRegionExecution(result,"put the brown bear into box4",view),"miss not prepared");
            Require(result.canExecute&&!result.needsClarification&&h.pinnedSource==teddy,"no source execution prepared");
            Require(h.pinnedDestination==box4&&result.destinationLabel==box4.name,"original destination changed");
            Require(float.IsNaN(result.objectX)&&float.IsNaN(result.objectY),"guessed pixel falsely claimed precise");
            Require(h.pinnedSourceRegionView==view&&h.SourceSelectionInsideRegion(view,h.pinnedSource,result.objectX,result.objectY),"prepared physical pin fails same region gate");
            Require(h.hasPinnedSourceRegionView,"source-region evidence presence was not recorded");
        });
        Check("model semantic veto cannot stop known transfer with real in-region toy and known box",()=>
        {
            var h=new Harness();h.toys.Add(Teddy4());h.pinnedDestination=new("Grid_Unit_04","box");
            var result=new VisionCommandResult{canExecute=false,needsClarification=false,reason="model found no bear"};
            Require(h.TryPrepareRegionExecution(result,"put bear into boxfour",Region())&&result.canExecute,"model veto incorrectly blocks eligible execution");
        });
        foreach(string words in new[]{"don't move the bear","do not put the toy into box4","never take that bear","why move the bear?","imagine you move the bear","不要移动熊","别放那个"})
        {
            string text=words;
            Check("negative/question intent is not a transfer: "+text,()=>Require(!HasTransferAction(text),"non-transfer accepted"));
        }
        foreach(string words in new[]{"put the brown bear into boxfour","Hello hello, put that bear into box four","Please move this one","把熊放进去"})
        {
            string text=words;
            Check("actual transfer intent accepted: "+text,()=>Require(HasTransferAction(text),"transfer intent lost"));
        }
        Check("fallback mode off preserves strict behavior",()=>
        {var h=new Harness();h.toys.Add(Teddy4());h.pinnedDestination=new("Box4","box");h.ExecuteBestRegionCandidateOnMiss=false;Require(!h.TryPrepareRegionExecution(new(){canExecute=true},"put bear into box4",Region()),"disabled fallback still executes");});
        Check("noise with no transfer intent does not trigger region movement",()=>
        {var h=new Harness();h.toys.Add(Teddy4());h.pinnedDestination=new("Box4","box");h.PendingOriginalCommand="hello";Require(!h.TryPrepareRegionExecution(new(){needsClarification=true},"hello",Region()),"noise executed");});
        Check("unknown destination cannot be replaced by invented box",()=>
        {var h=new Harness();h.toys.Add(Teddy4());Require(!h.TryPrepareRegionExecution(new(){needsClarification=true},"put bear there",Region()),"destination fabricated");});
        Console.WriteLine($"RESULT {passed} passed; {failed} failed. Actual production methods extracted. Physics, category names, floor region and controller/LLM APIs are simulated; no Unity/headset/model runtime validation.");
        return failed==0?0:1;
    }
}

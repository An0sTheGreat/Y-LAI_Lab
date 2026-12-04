namespace AgentOrchestrator;

// --self-test for the classes in this project, in the order App.xaml.cs ran them; each throws on a failure.
public static class CoreSelfTest
{
    public static void Run()
    {
        HubLogic.HubLogicSelfTest();
        WebServer.SelfTest();
        LocalApi.SelfTest();
        WebEvents.SelfTest();
    }
}

namespace AgentOrchestrator;

// --self-test for the classes in this project, in the order App.xaml.cs ran them; each throws on a failure.
public static class CoreSelfTest
{
    public static void Run()
    {
        LauncherLogic.SelfTest();
        ConversationStore.SelfTest();
        UsageStats.SelfTest();
        VramEstimate.SelfTest();
        HubLogic.HubLogicSelfTest();
        WebServer.SelfTest();
        WebApi.SelfTest();
        LocalApi.SelfTest();
        WebEvents.SelfTest();
        HubDownloader.HubDownloadSelfTest();
        ImageGen.ImageGenSelfTest();
        ModelShare.SelfTest();
        Tailscale.SelfTest();
        ImageShare.SelfTest();
        SyncStore.SelfTest();
        Profiles.SelfTest();
        Strata.SelfTest();
        Basalt.SelfTest();
        PlatformPaths.SelfTest();
        SecretStore.SelfTest();
        ApiKeys.SelfTest();
        SystemStats.SelfTest();
    }
}

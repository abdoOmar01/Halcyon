namespace Halcyon.Core;

/// <summary>
/// The command line Halcyon starts the web engine (Edge WebView2) with. Every feature name below was checked to
/// exist in the installed runtime (158.0.4370.45); Chromium ignores names it doesn't know, so a future runtime
/// that renames one just leaves that feature at its default.
/// </summary>
public static class EngineFlags
{
    /// <summary>Halcyon has no AI: these are the engine's AI features that can reach web pages or its own menus.</summary>
    public static readonly string[] NoAi =
    [
        // Built-in AI web APIs (LanguageModel, Summarizer, Writer, Rewriter, Proofreader, ...) that pages can call.
        "AIPromptAPI", "AIPromptAPIForWorkers", "AIPromptAPIMultimodalInput", "AILanguageModel",
        "AISummarizationAPI", "AISummarizationAPIForWorkers",
        "AIWriterAPI", "AIWriterAPIForWorkers", "AIRewriterAPI", "AIRewriterAPIForWorkers",
        "AIProofreadingAPI", "AIProofreaderAPI",
        "AIEmbeddingsAPI", "AIEmbeddingsAPIForWorkers", "AIDecisionModelAPI", "AIDecisionModelAPIForWorkers",
        // The on-device language models behind them (no model is downloaded or run).
        "OptimizationGuideOnDeviceModel", "OnDeviceModelService", "msEdgeOnDeviceModelExecution", "msEdgeLLMOnDeviceModelPrerelease",
        // "Help me write" and "Rewrite" in text boxes.
        "Compose", "msInlineComposeWebUI", "msEdgeComposeOnDeviceRewrite", "msEdgeComposeInlineStartWriting",
        "msEdgeComposeInlineRewriteContextMenuEntry", "msEdgeComposeInlineRewriteKeyboardSelectionEntry",
        "msEdgeComposeInlineRewriteMouseSelectionEntry",
        // Copilot entry points in the right-click menu, the PDF viewer and DevTools.
        "msEdgeAskCopilot", "msAskCopilotInPageContextualMenu", "msContextMenuAskCopilotImage", "msSendToCopilotInContextMenu",
        "msQuickSearchCopilotMenuForWeb",
        "msPdfContextMenuCopilotActions", "msPdfMiniMenuCopilotActions", "msPdfToolbarCopilotActions", "msPdfToolbarSummarize",
        "msPdfCopilotSummarizeNudge", "msPdfCreatePodcastCopilotAction",
        "msEdgeAIExplainConsoleError", "msEdgeDevToolsUseCopilotApi",
    ];

    /// <summary>
    /// Other engine features Halcyon turns off: Edge's sidebar. (SmartScreen stays available: it's switched per tab
    /// from Settings, because without it the engine holds every program download for a confirmation.)
    /// </summary>
    public static readonly string[] Other = ["msEdgeSidebarV2"];

    public static string Arguments => $"--disable-features={string.Join(',', Other.Concat(NoAi))} --no-first-run";
}

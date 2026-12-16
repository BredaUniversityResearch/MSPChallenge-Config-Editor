using MspConfig.Core.Documents;
using MspConfig.Core.Merge;

namespace MspConfig.Core.Editing;

/// <summary>Why an open config cannot be edited, in words for the moderator; null when it can.</summary>
public static class ReadOnlyReason
{
    public static string? For(OpenedConfig? opened, bool hasEditSession, bool canWrite)
    {
        if (opened == null) return null;
        if (hasEditSession) return canWrite ? null : "The folder was opened without write access, so nothing can be saved here.";
        if (opened.Entry.IsTemplate)
            return "This is a Scriban template. Templates are not edited here: edit the generic and region files, which can carry the Scriban fields.";
        return opened.Kind switch
        {
            ConfigKind.Complete => "This is a complete config (one file with everything). The editor edits the split format: a generic and its "
                + "regions. Split this config with the config tools (app:config:split) and edit the generic and the region files instead.",
            ConfigKind.Legacy => "This config is in the old format (one complete file). The editor edits the split format: a generic and its "
                + "regions. Normalize and split it with the config tools (app:config:normalize, app:config:split) and edit the results.",
            ConfigKind.Generic => "This generic has a parent generic. Only a generic without a parent can be edited for now.",
            ConfigKind.Region => "The parent chain of this region did not resolve, so its values cannot be merged. See Issues for the cause.",
            _ => "This file is not a config the editor can edit.",
        };
    }
}

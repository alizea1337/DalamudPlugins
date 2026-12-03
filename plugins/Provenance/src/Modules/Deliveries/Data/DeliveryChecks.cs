using System.Collections.Generic;
using Provenance.Core;
using Provenance.Core.Game;
using Provenance.Core.Logic.Diagnostics;
using Deliver = Provenance.Modules.Deliveries.Game.Deliveries;

namespace Provenance.Modules.Deliveries.Data;

/// <summary>The custom deliveries' fragile points for <c>/prov selfcheck</c>: the game's text of the scrip-cap question.</summary>
internal sealed class DeliveryChecks : ISelfCheckPart
{
    public string Feature => "Custom deliveries";

    public IEnumerable<CheckItem> Check()
        => GameChecks.AddonTexts(Feature, "the scrip-cap question", "that question is left alone, so the visit stops at it", Deliver.ScripCapQuestionRow);
}

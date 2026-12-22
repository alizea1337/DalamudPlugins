namespace Provenance.Core.Logic.Nav.Links;

/// <summary>Which of a zone's links a trip never takes, its re-plans included. Without a rule (<c>default</c>) it may take them all.</summary>
/// <param name="NoShards">No aethernet shard, a town's or a housing district's.</param>
/// <param name="NoPaid">No link that costs gil (a trip another plugin asked for).</param>
public readonly record struct LinkRules(bool NoShards = false, bool NoPaid = false);

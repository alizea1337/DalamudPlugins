using FFXIVClientStructs.FFXIV.Client.UI;
using FFXIVClientStructs.FFXIV.Component.GUI;
using Gambit.Logic;
using TableUI;
using GameCard = FFXIVClientStructs.FFXIV.Client.UI.AddonTripleTriad.TripleTriadCard;

namespace Gambit.Game;

internal static unsafe class MatchReader
{
    private static Rules? ReadRules(AtkUnitBase* addon, RuleNames labels)
    {
        // TripleTriad.uld group 191 contains four rule text lines and a frame.
        var group = addon->GetNodeById(191);
        if (Target.Visibility(group) != true) return null;
        List<string> lines = [];
        for (uint id = 192; id <= 195; id++)
        {
            var node = addon->GetNodeById(id);
            if (node == null || node->Type != NodeType.Text || node->ParentNode != group) return null;
            if (!node->IsVisible()) continue;
            string text = ((AtkTextNode*)node)->NodeText.ToString().Trim();
            if (text.Length != 0) lines.Add(text);
        }
        return labels.Parse(lines);
    }

    public static Card Face(GameCard card) => MatchInput.Face(card.NumSideU, card.NumSideR,
        card.NumSideD, card.NumSideL, (int)card.CardType);

    private static AtkResNode* Part(AtkComponentBase* component, int count, int index)
    {
        if (component == null || component->UldManager.NodeListCount != count ||
            component->UldManager.NodeList == null) return null;
        return component->UldManager.NodeList[index];
    }

    private static bool? Unlocked(GameCard card)
    {
        var inner = Part(card.CardDropControl, 3, 1);
        if (inner == null || (int)inner->Type < 1000) return null;
        var art = Part(((AtkComponentNode*)inner)->Component, 2, 0);
        if (art == null || !art->IsVisible()) return null;
        return art->MultiplyRed >= 100;
    }

    private static Card Exposed(AtkComponentBase* drop, Catalog catalog)
    {
        var inner = Part(drop, 3, 1);
        if (inner == null || (int)inner->Type < 1000) return default;
        var art = Part(((AtkComponentNode*)inner)->Component, 2, 0);
        if (art == null || (int)art->Type < 1000) return default;
        var image = Part(((AtkComponentNode*)art)->Component, 21, 3);
        if (!Target.Read(image).Valid) return default;
        int id = Target.Icon(image) - 87000;
        return id > 0 ? catalog.Rows.FirstOrDefault(e => e.Id == id)?.Face ?? default : default;
    }

    public static Target Bounds(GameCard card) => card.CardDropControl == null || card.CardDropControl->OwnerNode == null
        ? default : Target.Read(&card.CardDropControl->OwnerNode->AtkResNode);

    public static bool OurTurn(AddonTripleTriad* game) =>
        game->TurnState is TurnState.NormalMove or TurnState.MaskedMove && game->AtkValues != null &&
        game->AtkValuesCount > 23 && game->AtkValues[23].Type == AtkValueType.Int && game->AtkValues[23].Int == 1;

    public static Position? Read(AddonTripleTriad* game, Catalog catalog)
    {
        if (ReadRules(&game->AtkUnitBase, catalog.Labels) is not { } rules) return null;
        Piece[] board = new Piece[9];
        Card[] hand = new Card[5];
        bool[] available = new bool[5];
        List<Card> opponent = [];
        bool masked = game->TurnState == TurnState.MaskedMove;
        for (int cell = 0; cell < 9; cell++)
        {
            var square = game->Board[cell];
            if (!square.HasCard) continue;
            var face = Face(square);
            if ((int)square.CardOwner is not (1 or 2) || !catalog.Known(face)) return null;
            board[cell] = new(face, (int)square.CardOwner == 1);
        }
        for (int slot = 0; slot < 5; slot++)
        {
            var mine = game->BlueDeck[slot];
            if (mine.HasCard)
            {
                var face = Face(mine);
                if (!catalog.Known(face)) return null;
                hand[slot] = face;
                if (masked)
                {
                    if (Unlocked(mine) is not bool allowed) return null;
                    available[slot] = allowed;
                }
            }

            // Closed slots contribute only to the count. Use exposed faces under open rules.
            ref var theirs = ref game->RedDeck[slot];
            if (!theirs.HasCard) continue;
            Card shown = default;
            if ((rules & Rules.AllOpen) != 0)
            {
                shown = Face(theirs);
                if (!catalog.Known(shown)) return null;
            }
            else if ((rules & Rules.ThreeOpen) != 0) shown = Exposed(theirs.CardDropControl, catalog);
            opponent.Add(shown);
        }
        int? forced = masked ? MatchInput.Forced(available) : -1;
        if (forced == null) return null;
        return new(board, hand, opponent.ToArray(), rules, forced.Value);
    }
}

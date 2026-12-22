using Dalamud.Game.ClientState.Conditions;
using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Client.Game;

namespace NavAdapter;

internal sealed class GameMount(ICondition condition, IObjectTable objects) : IMount
{
    public bool Mounted => condition[ConditionFlag.Mounted] || condition[ConditionFlag.InFlight];

    public unsafe bool TrySummon()
    {
        if (Mounted || objects.LocalPlayer is not { IsDead: false } ||
            condition[ConditionFlag.MountOrOrnamentTransition] || condition[ConditionFlag.Casting] ||
            condition[ConditionFlag.BetweenAreas] || condition[ConditionFlag.BetweenAreas51] ||
            condition[ConditionFlag.Diving] || condition[ConditionFlag.InCombat] ||
            condition[ConditionFlag.OccupiedInCutSceneEvent] || condition[ConditionFlag.WatchingCutscene] ||
            condition[ConditionFlag.Unconscious]) return false;

        const uint mountRoulette = 9;
        var manager = ActionManager.Instance();
        return manager != null && manager->GetActionStatus(ActionType.GeneralAction, mountRoulette) == 0 &&
               manager->UseAction(ActionType.GeneralAction, mountRoulette);
    }
}

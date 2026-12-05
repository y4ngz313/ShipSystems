using System;
using System.Collections.Generic;
using Y4NGZCore.Modules;
using Y4NGZCore.Modules.Quota;

namespace Y4NGZCompany.ShipSystems.Layout
{
    /// <summary>
    /// Pays the <see cref="QuotaRewardKinds.ShipUpgrade"/> reward kind (#1702) through a free
    /// host grant. Engine-free: the grant and the session key are supplied, so the decisions
    /// run off-engine; <see cref="ShipSystemsModuleProviders"/> wires them to
    /// <see cref="ShipSystemsApi.ServerGrantUpgrade"/> and the refit ledger's generation.
    ///
    /// <para><b>One level per action.</b> <see cref="QuotaRewardGrant.TargetId"/> is the
    /// upgrade's enum name and the amount, rounded toward zero, must be exactly 1; an offer of
    /// several levels is several actions. A blank target or any other amount is a
    /// configuration error: it is answered <see cref="QuotaRewardResult.Deferred"/> with a
    /// warning and the grant is never attempted.</para>
    ///
    /// <para><b>Answers.</b> <see cref="ShipUpgradeGrantResult.Granted"/> is
    /// <see cref="QuotaRewardResult.Granted"/>; <see cref="ShipUpgradeGrantResult.AlreadyOwned"/>
    /// is <see cref="QuotaRewardResult.NoHeadroom"/> (the right owner, nothing left to add);
    /// every other verdict, including any added later, is
    /// <see cref="QuotaRewardResult.Deferred"/>. Neither of the last two consumes the
    /// action.</para>
    ///
    /// <para><b>Idempotency.</b> A grant adds the <em>next</em> level, so a replayed action
    /// granted again would add a second one. An action answered Granted answers Granted again
    /// without a second grant until the session generation moves (a new host session, a save
    /// load, a run reset); across sessions the offering feature's persisted ledger stops a
    /// consumed action coming back. The generation is read again after a successful grant,
    /// because the grant itself may load the host save and move it: the action belongs to the
    /// generation it was granted in.</para>
    /// </summary>
    internal sealed class ShipUpgradeRewardProvider : IQuotaRewardProvider
    {
        private readonly Func<string, ShipUpgradeGrantResult> _grant;
        private readonly Func<int> _sessionGeneration;
        private readonly HashSet<string> _grantedActions = new HashSet<string>(StringComparer.Ordinal);
        private bool _hasSession;
        private int _generation;

        internal ShipUpgradeRewardProvider(
            Func<string, ShipUpgradeGrantResult> grant,
            Func<int> sessionGeneration)
        {
            _grant = grant ?? throw new ArgumentNullException(nameof(grant));
            _sessionGeneration = sessionGeneration ?? throw new ArgumentNullException(nameof(sessionGeneration));
        }

        public string RewardKind => QuotaRewardKinds.ShipUpgrade;

        public QuotaRewardResult TryGrant(QuotaRewardGrant grant)
        {
            if (!grant.IsPayable)
                return QuotaRewardResult.Deferred;

            if (grant.TargetId.Length == 0)
            {
                ModuleDiagnostics.WarnOnce(
                    "quota.ship_upgrade.blank_target:" + grant.ActionId,
                    $"[QuotaRewards] ship_upgrade action '{grant.ActionId}' names no upgrade; it stays owed.");
                return QuotaRewardResult.Deferred;
            }

            if (Math.Truncate(grant.Amount) != 1d)
            {
                ModuleDiagnostics.WarnOnce(
                    "quota.ship_upgrade.amount:" + grant.ActionId,
                    $"[QuotaRewards] ship_upgrade action '{grant.ActionId}' asks for {grant.Amount} levels of " +
                    $"'{grant.TargetId}'; one action grants exactly one level, so it stays owed.");
                return QuotaRewardResult.Deferred;
            }

            ForgetGrantedActionsOnNewSession();
            if (_grantedActions.Contains(grant.ActionId))
                return QuotaRewardResult.Granted;

            switch (_grant(grant.TargetId))
            {
                case ShipUpgradeGrantResult.Granted:
                    ForgetGrantedActionsOnNewSession();
                    _grantedActions.Add(grant.ActionId);
                    return QuotaRewardResult.Granted;
                case ShipUpgradeGrantResult.AlreadyOwned:
                    return QuotaRewardResult.NoHeadroom;
                default:
                    return QuotaRewardResult.Deferred;
            }
        }

        private void ForgetGrantedActionsOnNewSession()
        {
            int generation = _sessionGeneration();
            if (_hasSession && generation == _generation)
                return;

            _grantedActions.Clear();
            _generation = generation;
            _hasSession = true;
        }
    }
}

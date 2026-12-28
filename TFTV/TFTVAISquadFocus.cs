using PhoenixPoint.Tactical.Entities;
using System.Collections.Generic;
using System.Linq;

namespace TFTV
{
    internal static partial class TFTVAISquadPlanner
    {
        #region pass: mind control hold

        /// <summary>
        /// Predicts which soldier each mind controller is going to take (MindControlReservations) and holds the whole
        /// side's fire on that soldier until the controller has had its go, been stopped, or spent its mind control.
        /// Runs every turn whatever the side's size, as the reservations did before the planner existed.
        /// </summary>
        private sealed class MindControlHoldPass : ISquadPass
        {
            internal const string Source = "mind control hold";

            public string Name => Source;

            public bool IsEnabled => true;

            public bool NeedsSmartActors => false;

            public void Plan(SquadContext context, SquadPlan plan)
            {
                TFTVAICombatAbilities.MindControlReservations.PredictMindControlTargets(context.Actors);
                AddHoldWeights(plan);
            }

            /// <summary>
            /// Before each actor of the side starts acting: redo the prediction with the board as it is now and, if a
            /// reservation changed, rewrite the hold weights before that actor scores its attacks.
            /// </summary>
            internal static void Refresh(SquadPlan plan)
            {
                if (plan != null && TFTVAICombatAbilities.MindControlReservations.Refresh())
                {
                    plan.RemoveWeights(Source);
                    AddHoldWeights(plan);
                }
            }

            private static void AddHoldWeights(SquadPlan plan)
            {
                foreach (KeyValuePair<TacticalActor, TacticalActorBase> reservation in TFTVAICombatAbilities.MindControlReservations.Pending())
                {
                    TacticalActor controller = reservation.Key;
                    TacticalActorBase target = reservation.Value;

                    plan.AddWeight(null, target, 0f, $"{controller.DisplayName} is going to mind control it", Source,
                        exempt: controller,
                        stillApplies: () => TFTVAICombatAbilities.MindControlReservations.IsPending(controller, target));
                }
            }
        }

        #endregion
    }
}

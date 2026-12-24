using System;
using System.Linq;
using Framework.Core.Concurrency;
using Game.Core.Db;
using SqlSugar;

namespace Game.Core.GM_GuideProgress
{
    public sealed class GM_GuideProgressMgr
    {
        public static GM_GuideProgressMgr Instance { get; } = new GM_GuideProgressMgr();
        private GM_GuideProgressMgr() { }

        // Guide_flow currently contains the consecutive step IDs 1 through 27.
        public static bool IsValidStep(int step) => step is >= 1 and <= 27 or 32;

        public int Read(long playerId)
        {
            using var dbLease = DBService.Instance.RentGame();
            var db = dbLease.Client;
            return Read(db, playerId);
        }

        public int Save(long playerId, int step)
        {
            if (playerId <= 0 || !IsValidStep(step)) throw new ArgumentOutOfRangeException();
            using var lease = PlayerOperationLock.Acquire(playerId);
            using (lease.Enter())
            {
                using var dbLease = DBService.Instance.RentGame();
                var db = dbLease.Client;
                db.Ado.ExecuteCommand(
                    "UPDATE player SET last_completed_guide_step=@step WHERE id=@id AND last_completed_guide_step<@step",
                    new SugarParameter("@step", step), new SugarParameter("@id", playerId));
                return Read(db, playerId);
            }
        }

        private static int Read(SqlSugarClient db, long playerId) => db.Ado.SqlQuery<int>(
            "SELECT last_completed_guide_step FROM player WHERE id=@id",
            new SugarParameter("@id", playerId)).Single();
    }
}

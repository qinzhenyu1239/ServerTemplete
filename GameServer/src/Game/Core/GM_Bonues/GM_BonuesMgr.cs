using Framework.Core.Utils;
using Game.Datas.DBEntities;
using Game.Core.Db;
using System;
using System.Collections.Generic;
using System.Reflection;
using System.Threading.Tasks;
using Game.Utils;


/*
 * 奖励类型的ID编码:  100000类 100001  ---> 100000类的第1种,  ....;
 * 200000类200001---->200000的第1种，依此类推;
 */

namespace Game.Core.GM_Bonues
{
    public class GM_BonuesMgr {

        public static GM_BonuesMgr Instance = new GM_BonuesMgr();

        private NLog.Logger logger = NLog.LogManager.GetCurrentClassLogger();

        public void Init() {
           
        }

        public bool GenBonues(long playerId, int typeId, string desic, int duration, 
            int b1 = 0, int b2 = 0, int b3 = 0, int b4 = 0, int b5 = 0) {

            Bonues dbBonues = new Bonues();
            dbBonues.uid = playerId;
            dbBonues.tid = typeId;
            dbBonues.bonuesDesic = desic;
            dbBonues.status = 0;
            dbBonues.time = (int)UtilsHelper.Timestamp();
            dbBonues.endTime = (duration <= 0) ? -1 : dbBonues.time + duration;

            dbBonues.bonues1 = b1;
            dbBonues.bonues2 = b2;
            dbBonues.bonues3 = b3;
            dbBonues.bonues4 = b4;
            dbBonues.bonues5 = b5;

            _ = SaveBonuesAsync(dbBonues, insert: true);

            return true;
        }

        private bool ApplayBonuesToPlayer(Bonues dbBonues) {
            if (dbBonues != null && dbBonues.tid / 100000 == 1) return false;
            if (dbBonues == null || dbBonues.status != 0)
            {
                return false;
            }

            MethodInfo method = null;
            int mainKey = ((dbBonues.tid) / 100000) * 100000;
            method = RuleProcesserFactory.GetProcesser((int)RuleType.Bonues, "Applay", dbBonues.tid, mainKey);
            
            if (method == null)
            {
                logger.Warn($"unkonw BonuesType: {dbBonues.tid}");
                return false;
            }

            method.Invoke(null, new object[] { dbBonues });

            return true;
        }

        public bool RecvBonues(long bonuesId, Bonues dbBonues = null) {
            if (dbBonues != null && dbBonues.tid / 100000 == 1) return false;

            if (dbBonues != null) {
                dbBonues = GetBonuesBy(bonuesId);
            } 

            bool ret = this.ApplayBonuesToPlayer(dbBonues);
            if (!ret) {
                return false;
            }

            dbBonues.status = 1;
            _ = SaveBonuesAsync(dbBonues, insert: false);

            return true;
        }

        public Bonues GenAndRecvBonues(long playerId, int typeId, string desic, int duration,
            int b1 = 0, int b2 = 0, int b3 = 0, int b4 = 0, int b5 = 0)
        {
            Bonues dbBonues = new Bonues();
            dbBonues.uid = playerId;
            dbBonues.tid = typeId;
            dbBonues.bonuesDesic = desic;
            dbBonues.status = 0;
            dbBonues.time = (int)UtilsHelper.Timestamp();
            dbBonues.endTime = (duration <= 0) ? -1 : dbBonues.time + duration;

            dbBonues.bonues1 = b1;
            dbBonues.bonues2 = b2;
            dbBonues.bonues3 = b3;
            dbBonues.bonues4 = b4;
            dbBonues.bonues5 = b5;

            if (!this.ApplayBonuesToPlayer(dbBonues)) return null;

            dbBonues.status = 1;
            _ = SaveBonuesAsync(dbBonues, insert: true);

            return dbBonues;
        }


        private Bonues CalcBonuesToPlayer(long playerId, int typeId, object param) {
            MethodInfo method = null;
            int mainKey = ((typeId) / 100000) * 100000;
            method = RuleProcesserFactory.GetProcesser((int)RuleType.Bonues, "Calc", typeId, mainKey);

            if (method == null)
            {
                logger.Warn($"unkonw BonuesType: {typeId}");
                return null;
            }

            Game.Datas.DBEntities.Bonues dbBonues = (Game.Datas.DBEntities.Bonues)method.Invoke(null, new object[] { playerId, typeId, param });
            return dbBonues;
        }

        // 将计算奖励的放到奖励计算的规则里面
        public void GenBonuesToPlayer(long playerId, int typeId, object param = null) {
           

            Bonues dbBonues = this.CalcBonuesToPlayer(playerId, typeId, param);
            if (dbBonues == null) {
                return;
            }

            _ = SaveBonuesAsync(dbBonues, insert: true);
        }

        public void GenAndRecvBonuesToPlayer(long playerId, int typeId, object param = null)
        {
            Bonues dbBonues = this.CalcBonuesToPlayer(playerId, typeId, param);
            if (dbBonues == null) {
                return;
            }


            if (!this.ApplayBonuesToPlayer(dbBonues)) return;
            dbBonues.status = 1;

            _ = SaveBonuesAsync(dbBonues, insert: true);
        }

        // These writes can outlive the worker request and must own their client until completion.
        private async Task SaveBonuesAsync(Bonues reward, bool insert)
        {
            try
            {
                using var db = DBService.Instance.GetGameInstance();
                if (insert)
                    await db.Insertable(reward).ExecuteCommandAsync().ConfigureAwait(false);
                else
                    await db.Updateable(reward).Where(it => it.id == reward.id).ExecuteCommandAsync().ConfigureAwait(false);
            }
            catch (Exception error)
            {
                logger.Error(error, "Failed to persist reward for player {0}.", reward.uid);
            }
        }

        public Bonues[] PullingBonuesData(long playerId, int typeId) {
            using var dbLease = DBService.Instance.RentGame();
            return dbLease.Client.Queryable<Bonues>().Where(it => it.uid == playerId).ToArray();
        }

        public Bonues GetBonuesBy(long bonuesId) {
            using var dbLease = DBService.Instance.RentGame();
            return dbLease.Client.Queryable<Bonues>().First(it => it.id == bonuesId);
        }
    }
}

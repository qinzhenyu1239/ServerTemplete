using Game.Core.Db;
using Game.Datas.GMEntities;
using Game.Datas.DBEntities;
using Framework.Core.Concurrency;
using Game.Datas.Messages;
using Game.Utils;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Threading.Tasks;

namespace Game.Core.GM_Backpack
{
    public class GM_BackpackMgr
    {
        public static GM_BackpackMgr Instance = new GM_BackpackMgr();

        private NLog.Logger logger = null;

        
        public void Init() {
            this.logger = NLog.LogManager.GetCurrentClassLogger();
        }

        private int MainType(int tid) {
            return (tid / 10000) * 10000;
        }

        public void LoadBackpackComponent(GM_PlayerEntity entity)
        {
            var loaded = new Dictionary<int, List<PackItem>>();
            using var dbLease = DBService.Instance.RentGame();
            var db = dbLease.Client;
            Gamegoods[] gameGoods = db
                .Queryable<Game.Datas.DBEntities.Gamegoods>()
                .Where(it => it.uid == entity.uPlayer.playerInfo.id)
                .ToArray();

            foreach (Game.Datas.DBEntities.Gamegoods gameGood in gameGoods)
            {
                var item = new PackItem
                {
                    goods = gameGood,
                    strengData = null
                };
                if (!loaded.TryGetValue(gameGood.tid, out var goodsSet))
                    loaded.Add(gameGood.tid, goodsSet = new());
                goodsSet.Add(item);
            }
            entity.uBackpack.packItems = loaded;
        }

        public Dictionary<int, List<GoodsItem>> GetBackpackData(GM_PlayerEntity player)
        {
            using var lease = PlayerOperationLock.Acquire(player.uPlayer.playerInfo.id);
            using (lease.Enter())
            {
                if (player.uBackpack.packItems == null) LoadBackpackComponent(player);
                return GetBackpackData(ref player.uBackpack);
            }
        }

        private Dictionary<int, List<GoodsItem>> GetBackpackData(ref BackpackComponent backpack) {
            // 药水类: 30000  ===> [物品1， 物品2， 物品3]
            var ret = new Dictionary<int, List<GoodsItem>>();
            foreach (var k in backpack.packItems.Keys) {
                List<PackItem> items = backpack.packItems[k];
                for (int i = 0; i < items.Count; i++) {
                    PackItem item = items[i];

                    int mainType = this.MainType(item.goods.tid);
                    GoodsItem goods = new GoodsItem();
                    goods.num = item.goods.num;
                    goods.typeId = item.goods.tid;
                    goods.strengData = item.goods.strengData;

                    List<GoodsItem> goodsSet = null;
                    if (ret.ContainsKey(mainType)) {
                        goodsSet = ret[mainType];
                    }
                    else {
                        goodsSet = new List<GoodsItem>();
                        ret.Add(mainType, goodsSet);
                    }
                    goodsSet.Add(goods);
                }
            }
            return ret;
        }

        public bool UpdateGoodsWithTid(GM_PlayerEntity entity, int tid, int num)
        {
            if (tid <= 0 || num == 0) return false;
            long playerId = entity.uPlayer.playerInfo.id;
            using var lease = PlayerOperationLock.Acquire(playerId);
            using (lease.Enter())
            {
                try
                {
                    if (entity.uBackpack.packItems == null) LoadBackpackComponent(entity);
                    using var dbLease = DBService.Instance.RentGame();
                    var db = dbLease.Client;
                    if (!entity.uBackpack.packItems.TryGetValue(tid, out var items))
                    {
                        if (num < 0) return false;
                        var goods = new Gamegoods { uid = playerId, tid = tid, num = num };
                        if (db.Insertable(goods).ExecuteCommand() != 1) return false;
                        // Reload the generated identity on the next access.
                        entity.uBackpack = default;
                        return true;
                    }
                    if (items.Count != 1) return false;
                    var current = items[0].goods;
                    long next = (long)current.num + num;
                    if (next < 0 || next > int.MaxValue) return false;
                    int affected = db.Ado.ExecuteCommand(
                        "UPDATE gamegoods SET num=@next WHERE id=@id AND uid=@playerId AND tid=@tid AND num=@expected",
                        new { next, current.id, playerId, tid, expected = current.num });
                    if (affected != 1)
                    {
                        entity.uBackpack = default;
                        return false;
                    }
                    current.num = (int)next;
                    return true;
                }
                catch (Exception error)
                {
                    entity.uBackpack = default;
                    logger?.Error(error, $"Failed to update legacy backpack for player {playerId}.");
                    return false;
                }
            }
        }

        public bool DoGoodsActionWithTid(GM_PlayerEntity entity, int tid, string actionName, object param)
        {
            using var lease = PlayerOperationLock.Acquire(entity.uPlayer.playerInfo.id);
            using (lease.Enter())
            {
                if (entity.uBackpack.packItems == null) LoadBackpackComponent(entity);
                return DoGoodsActionLocked(entity, tid, actionName, param);
            }
        }

        private bool DoGoodsActionLocked(GM_PlayerEntity entity, int tid, string actionName, object param)
        {
            if (entity.uBackpack.packItems.ContainsKey(tid))
            {
                // 
                List<PackItem> items = entity.uBackpack.packItems[tid];
                if (items.Count > 1)
                {
                    this.logger.Error($"tid:{tid} has multi PackItem");
                    return false;
                }
                // end

                MethodInfo m = RuleProcesserFactory.GetProcesser((int)RuleType.Backpack, actionName, tid, this.MainType(tid));
                if (m == null) {
                    this.logger.Error($"tid:{tid} has action: {actionName} func is null");
                    return false;
                }

                return (bool)(m.Invoke(null, new object[] { entity, items[0], param }));

            }

            return false;
        }
    }
}

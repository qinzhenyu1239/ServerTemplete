using System;
using System.Linq;
using System.Text;

namespace Game.Datas.DBEntities
{
    ///<summary>
    ///角色任务和活动奖励领取记录
    ///</summary>
    public partial class Player_task_reward_claim
    {
           public Player_task_reward_claim(){


           }
           /// <summary>
           /// Desc:角色ID
           /// Default:
           /// Nullable:False
           /// </summary>           
           public long player_id {get;set;}

           /// <summary>
           /// Desc:1主线，2成就，3每日，4每周，5活动
           /// Default:
           /// Nullable:False
           /// </summary>           
           public short task_category {get;set;}

           /// <summary>
           /// Desc:与任务进度使用相同的周期规则
           /// Default:
           /// Nullable:False
           /// </summary>           
           public ulong period_id {get;set;}

           /// <summary>
           /// Desc:刷新周期起点Unix秒，固定期次为0，每日为北京时间当天零点，每周为北京时间周一零点
           /// Default:0
           /// Nullable:False
           /// </summary>           
           public ulong cycle_start_at {get;set;}

           /// <summary>
           /// Desc:1任务奖励，2七日积分宝箱
           /// Default:
           /// Nullable:False
           /// </summary>           
           public short reward_kind {get;set;}

           /// <summary>
           /// Desc:任务奖励对应Task.ID，积分宝箱对应SevenIntegral.ID
           /// Default:
           /// Nullable:False
           /// </summary>           
           public int target_id {get;set;}

           /// <summary>
           /// Desc:实际发放奖励快照，包含道具ID和发放数量
           /// Default:
           /// Nullable:False
           /// </summary>           
           public string reward_snapshot_json {get;set;}

           /// <summary>
           /// Desc:可选的领取请求幂等ID
           /// Default:
           /// Nullable:True
           /// </summary>           
           public string operation_id {get;set;}

           /// <summary>
           /// Desc:领取成功时间（UTC）
           /// Default:
           /// Nullable:False
           /// </summary>           
           public DateTime claimed_at {get;set;}

    }
}

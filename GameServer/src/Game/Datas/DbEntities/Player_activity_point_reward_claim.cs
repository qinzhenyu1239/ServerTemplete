using System;
using System.Linq;
using System.Text;

namespace Game.Datas.DBEntities
{
    ///<summary>
    ///角色活动积分达标奖励领取记录
    ///</summary>
    public partial class Player_activity_point_reward_claim
    {
           public Player_activity_point_reward_claim(){


           }
           /// <summary>
           /// Desc:角色ID
           /// Default:
           /// Nullable:False
           /// </summary>           
           public long player_id {get;set;}

           /// <summary>
           /// Desc:活动类型，1七日活动
           /// Default:
           /// Nullable:False
           /// </summary>           
           public short activity_type {get;set;}

           /// <summary>
           /// Desc:活动期次ID，按配置行区分期次时使用Activity.ID
           /// Default:
           /// Nullable:False
           /// </summary>           
           public ulong activity_period_id {get;set;}

           /// <summary>
           /// Desc:刷新周期起点Unix秒，固定期次为0，每日为北京时间当天零点，每周为北京时间周一零点
           /// Default:0
           /// Nullable:False
           /// </summary>           
           public ulong cycle_start_at {get;set;}

           /// <summary>
           /// Desc:该期积分档位配置ID，七日活动对应SevenIntegral.ID
           /// Default:
           /// Nullable:False
           /// </summary>           
           public int reward_id {get;set;}

           /// <summary>
           /// Desc:用于判断积分门槛的道具ID，七日活动对应SevenIntegral.ItemID
           /// Default:
           /// Nullable:False
           /// </summary>           
           public int point_item_id {get;set;}

           /// <summary>
           /// Desc:领取时的积分门槛，七日活动对应SevenIntegral.Integral
           /// Default:
           /// Nullable:False
           /// </summary>           
           public ulong required_points {get;set;}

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

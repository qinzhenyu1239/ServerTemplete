using System;
using System.Linq;
using System.Text;

namespace Game.Datas.DBEntities
{
    ///<summary>
    ///排行榜活动实例及运行状态
    ///</summary>
    public partial class Activity
    {
           public Activity(){


           }
           /// <summary>
           /// Desc:活动实例ID
           /// Default:
           /// Nullable:False
           /// </summary>           
           public long id {get;set;}

           /// <summary>
           /// Desc:活动唯一编码
           /// Default:
           /// Nullable:False
           /// </summary>           
           public string activity_code {get;set;}

           /// <summary>
           /// Desc:活动类型：每日、每周、赛季、限时活动
           /// Default:
           /// Nullable:False
           /// </summary>           
           public int activity_type {get;set;}

           /// <summary>
           /// Desc:关联排行榜类型
           /// Default:0
           /// Nullable:False
           /// </summary>           
           public int rank_type {get;set;}

           /// <summary>
           /// Desc:周期或活动轮次编码
           /// Default:
           /// Nullable:False
           /// </summary>           
           public string period_code {get;set;}

           /// <summary>
           /// Desc:活动名称快照
           /// Default:
           /// Nullable:False
           /// </summary>           
           public string name {get;set;}

           /// <summary>
           /// Desc:活动开始Unix秒
           /// Default:
           /// Nullable:False
           /// </summary>           
           public long start_time {get;set;}

           /// <summary>
           /// Desc:活动结束Unix秒
           /// Default:
           /// Nullable:False
           /// </summary>           
           public long end_time {get;set;}

           /// <summary>
           /// Desc:计划结算Unix秒，0表示未设置
           /// Default:0
           /// Nullable:False
           /// </summary>           
           public long settle_time {get;set;}

           /// <summary>
           /// Desc:0准备中，1进行中，2已冻结，3结算中，4发奖中，5已结算，6已关闭
           /// Default:0
           /// Nullable:False
           /// </summary>           
           public int status {get;set;}

           /// <summary>
           /// Desc:实际冻结Unix秒
           /// Default:0
           /// Nullable:False
           /// </summary>           
           public long frozen_time {get;set;}

           /// <summary>
           /// Desc:实际结算完成Unix秒
           /// Default:0
           /// Nullable:False
           /// </summary>           
           public long settled_time {get;set;}

           /// <summary>
           /// Desc:奖励发放完成Unix秒
           /// Default:0
           /// Nullable:False
           /// </summary>           
           public long reward_finished_time {get;set;}

           /// <summary>
           /// Desc:最近一次处理错误
           /// Default:
           /// Nullable:True
           /// </summary>           
           public string last_error {get;set;}

           /// <summary>
           /// Desc:乐观锁版本
           /// Default:0
           /// Nullable:False
           /// </summary>           
           public int version {get;set;}

    }
}

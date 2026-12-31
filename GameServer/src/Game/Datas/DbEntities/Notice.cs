using System;
using System.Linq;
using System.Text;

namespace Game.Datas.DBEntities
{
    ///<summary>
    ///公告及区服投放范围
    ///</summary>
    public partial class Notice
    {
           public Notice(){


           }
           /// <summary>
           /// Desc:公告编号
           /// Default:
           /// Nullable:False
           /// </summary>
           public long Id {get;set;}

           /// <summary>
           /// Desc:每次保存递增
           /// Default:1
           /// Nullable:False
           /// </summary>
           public long Revision {get;set;}

           /// <summary>
           /// Desc:首次及重新发布递增
           /// Default:0
           /// Nullable:False
           /// </summary>
           public long PublishNo {get;set;}

           /// <summary>
           /// Desc:创建草稿操作号
           /// Default:
           /// Nullable:False
           /// </summary>
           public string CreateOperationId {get;set;}

           /// <summary>
           /// Desc:创建请求摘要
           /// Default:
           /// Nullable:False
           /// </summary>
           public string CreateRequestHash {get;set;}

           /// <summary>
           /// Desc:最后成功的写操作
           /// Default:
           /// Nullable:False
           /// </summary>
           public string LastOperationId {get;set;}

           /// <summary>
           /// Desc:最后一次请求摘要
           /// Default:
           /// Nullable:False
           /// </summary>
           public string LastRequestHash {get;set;}

           /// <summary>
           /// Desc:1版本 2维护 3修复 4其他
           /// Default:
           /// Nullable:False
           /// </summary>
           public byte Type {get;set;}

           /// <summary>
           /// Desc:左侧页签标题
           /// Default:
           /// Nullable:False
           /// </summary>
           public string TabTitle {get;set;}

           /// <summary>
           /// Desc:客户端资源名
           /// Default:
           /// Nullable:False
           /// </summary>
           public string IconKey {get;set;}

           /// <summary>
           /// Desc:公告标题
           /// Default:
           /// Nullable:False
           /// </summary>
           public string Title {get;set;}

           /// <summary>
           /// Desc:有序文本和图片块
           /// Default:
           /// Nullable:False
           /// </summary>
           public string BodyJson {get;set;}

           /// <summary>
           /// Desc:数值越大越靠前
           /// Default:0
           /// Nullable:False
           /// </summary>
           public int SortOrder {get;set;}

           /// <summary>
           /// Desc:0全服 1指定区服
           /// Default:
           /// Nullable:False
           /// </summary>
           public byte Scope {get;set;}

           /// <summary>
           /// Desc:指定服整数数组，全服存空数组
           /// Default:
           /// Nullable:False
           /// </summary>
           public string ServerIds {get;set;}

           /// <summary>
           /// Desc:登录前公开
           /// Default:true
           /// Nullable:False
           /// </summary>
           public bool ShowBeforeLogin {get;set;}

           /// <summary>
           /// Desc:登录页自动弹出
           /// Default:true
           /// Nullable:False
           /// </summary>
           public bool PopupBeforeLogin {get;set;}

           /// <summary>
           /// Desc:进服自动弹出
           /// Default:true
           /// Nullable:False
           /// </summary>
           public bool PopupOnEnter {get;set;}

           /// <summary>
           /// Desc:在线生效时自动弹出
           /// Default:true
           /// Nullable:False
           /// </summary>
           public bool PopupOnline {get;set;}

           /// <summary>
           /// Desc:0草稿 1发布 2下架
           /// Default:0
           /// Nullable:False
           /// </summary>
           public byte Status {get;set;}

           /// <summary>
           /// Desc:展示开始，包含
           /// Default:
           /// Nullable:False
           /// </summary>
           public DateTime StartUtc {get;set;}

           /// <summary>
           /// Desc:展示结束，不包含
           /// Default:
           /// Nullable:True
           /// </summary>
           public DateTime? EndUtc {get;set;}

           /// <summary>
           /// Desc:本批发布时间
           /// Default:
           /// Nullable:True
           /// </summary>
           public DateTime? PublishedUtc {get;set;}

           /// <summary>
           /// Desc:本批生效时间
           /// Default:
           /// Nullable:True
           /// </summary>
           public DateTime? ActivatedUtc {get;set;}

           /// <summary>
           /// Desc:创建时间
           /// Default:
           /// Nullable:False
           /// </summary>
           public DateTime CreatedUtc {get;set;}

           /// <summary>
           /// Desc:最近编辑时间
           /// Default:
           /// Nullable:False
           /// </summary>
           public DateTime UpdatedUtc {get;set;}

    }
}

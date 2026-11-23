using R.Character;
using R.Interaction;
using R.Stat;
using R.UI;
using Cysharp.Threading.Tasks;
using TowerDefence.Networking.Integration;
using System.Collections.Generic;
using System.Text;
using System.Threading.Tasks;
using TMPro;
using UniFramework.Event;
using UnityEngine;
using UnityEngine.UI;
using static Codice.Client.Common.EventTracking.TrackFeatureUseEvent.Features.DesktopGUI.Filters;
public class ItemTips : MonoBehaviour, IUIPanel
{
    // Start is called before the first frame update
    public Button button;
    public GameObject Icon;

    public List<GameObject> games1 = new List<GameObject>();
    public List<GameObject> games2 = new List<GameObject>();
    public StatTable table;
    public DataStorage date;
    public int id;
    private Button _useButton;
    private int _useViewVersion;
    public GameObject GameObject => gameObject;
    public TMP_Text Consumption;
    public TMP_Text SKillName;
    public TMP_Text Description;
    public ScrollRect scroll;
    public GemstoneSlot slot;

    private void OnEnable()
    {
        UniEvent.AddListener<EventMessage_UpDateItemTips>(OnUpItemTips);
        UniEvent.AddListener<BackpackUseStateChangedEvent>(OnBackpackState);
        OnBackpackState(null);
    }
    private void OnDisable()
    {
        UniEvent.RemoveListener<EventMessage_UpDateItemTips>(OnUpItemTips);
        UniEvent.RemoveListener<BackpackUseStateChangedEvent>(OnBackpackState);
        _useViewVersion++;
        Reset();
    }

    private void OnUpItemTips(IEventMessage message)
    {
        var msg = message as EventMessage_UpDateItemTips;
        ShowTips(msg.StatsTable);
    }
    private void Awake()
    {
        date = GameObject.Find("DataStorage").GetComponent<DataStorage>();
        _useButton = transform.Find("Button").GetComponent<Button>();
    }

    void Start()
    {
        button.onClick.AddListener(() =>
        {
            UIMgr.Singleton.ConcealUI(nameof(ItemTips));
            //this.transform.gameObject.SetActive(false);
        });
        this.transform.Find("Button").GetComponent<Button>().onClick.AddListener(() =>
        {
            if (GameMgr.HasInstance && GameMgr.Singleton.UsesServerItems)
            {
                UseServerItemAsync().Forget();
                return;
            }
            if (table.GetISBox() == 1)//瀹濈浣跨敤
            {
                if (table.GetIsUsable() == true)
                {
                    List<Dictionary<int, int>> pairs = ItemMgr.Singleton.GetDropGroupItem(table.GetDrop_Group_ID());
                    foreach (var item in pairs)
                    {
                        foreach (var it in item)
                        {
                            if (it.Key == 10001)
                            {
                                date.Gold += it.Value;
                                date.UpGold(it.Value);
                            }
                            else if (it.Key == 10004)
                            {
                                GameMgr.Singleton.StatsTable.AddLVExp(it.Value);
                            }
                            else
                            {
                                foreach (var itr in ItemMgr.Singleton.dataDict)
                                {
                                    if (itr.Value.GetID() == it.Key.ToString())
                                    {
                                        StatTable stat = new StatTable();
                                        stat.Write(itr.Value);
                                        stat.SetStack(it.Value);
                                        new EventMessage_AddItem(stat);
                                        //date.AddItem(stat);
                                    }
                                }
                            }
                        }
                    }
                    date.DisItem(int.Parse(table.GetID()));
                    UIMgr.Singleton.ConcealUI(nameof(ItemTips));
                    new EventMessage_UpDateBag();
                }
            }
            else
            {
                if (table.GetIsUsable() == true)
                {

                }
            }
        });
        this.transform.Find("equip").GetComponent<Button>().onClick.AddListener(() =>
        {

            if (table.GetIsonUse() == false)
            {
                table.SetIsonUse(true);
                date.Equipage(table);
                UIMgr.Singleton.ConcealUI(nameof(ItemTips));
                ShowType("+", table);
                date.UpdateAmplification();
                new EventMessage_UpDateBag();
            }

        });
        this.transform.Find("Unequip").GetComponent<Button>().onClick.AddListener(() =>
        {
            if (table.GetIsonUse() == true)
            {
                table.SetIsonUse(false);
                date.UnEquip(table.GetEquipTypeNum());
                UIMgr.Singleton.ConcealUI(nameof(ItemTips));
                ShowType("-", table);
                date.UpdateAmplification();
                new EventMessage_UpDateBag();
            }
        });




        this.transform.Find("Update").GetComponent<Button>().onClick.AddListener(() =>
        {

            if (id != 99999)
            {
                if (ItemMgr.Singleton.EquipLevel[id] < 100)
                {
                    foreach (var item in CharacterMgr.Singleton.equipDict)
                    {
                        if (item.Value.GetEquipTypeNum() == id)
                        {
                            string ItemID = "";
                            foreach (var it in item.Value.GetItemID().Split('|'))
                            {
                                ItemID = it.Split(',')[0] + "," + (int.Parse(it.Split(',')[1]) * (ItemMgr.Singleton.EquipLevel[id] + 1)).ToString() + "|";
                            }
                            if (date.CheckCostEnough(ItemID) == true)
                            {
                                foreach (var it in item.Value.GetItemID().Split('|'))
                                {

                                    new EventMessage_RemoveItem(int.Parse(it.Split(',')[0]), int.Parse(it.Split(',')[1]) * (ItemMgr.Singleton.EquipLevel[id] + 1));
                                }

                                date.UpgradeSlotLevel(id);
                                date.UpdateAmplification();
                                UIMgr.Singleton.ConcealUI(nameof(ItemTips));
                                var uITask = UIMgr.Singleton.ShowUI(nameof(Tips));
                                uITask.ContinueWith(task =>
                                {
                                    if (task.IsCompletedSuccessfully && task.Result != null)
                                    {
                                        task.Result.GameObject.GetComponent<Tips>().ShowtMP("鍗囩骇鎴愬姛褰撳墠绛夌骇:" + ItemMgr.Singleton.EquipLevel[id], 1);
                                    }
                                }, TaskScheduler.FromCurrentSynchronizationContext());
                            }
                            else
                            {
                                var uITask = UIMgr.Singleton.ShowUI(nameof(Tips));
                                uITask.ContinueWith(task =>
                                {
                                    if (task.IsCompletedSuccessfully && task.Result != null)
                                    {
                                        task.Result.GameObject.GetComponent<Tips>().ShowtMP("閬撳叿涓嶈冻", 1);
                                    }
                                }, TaskScheduler.FromCurrentSynchronizationContext());
                            }
                        }
                    }
                }
                new EventMessage_UpDateBag();
            }

            scroll.gameObject.SetActive(false);
        });

    }
    public void ShowType(string symbol, StatTable stat)
    {
        var uITask = UIMgr.Singleton.ShowUI(nameof(Tips));
        uITask.ContinueWith(task =>
        {
            if (task.IsCompletedSuccessfully && task.Result != null)
            {
                StringBuilder sb = new StringBuilder();
                foreach (var item in stat.GetRateValue().Split('|'))
                {
                    int type = int.Parse(item.Split(',')[0]);
                    int num = int.Parse(item.Split(',')[1]);
                    int ison = 0;
                    if (item.Split(',').Length > 2)
                    {
                        ison = int.Parse(item.Split(',')[2]);
                    }
                    string rate = string.Empty;
                    switch (type)
                    {
                        case 1:
                            if (ison == 0)
                            {
                                rate = LocalizationMgr.Singleton.GetLangText("2022") + num;
                            }
                            else
                            {
                                rate = LocalizationMgr.Singleton.GetLangText("2022") + date.Attr(ItemMgr.Singleton.EquipLevel[id], num);
                            }

                            break;
                        case 2:
                            if (ison == 0)
                            {
                                rate = LocalizationMgr.Singleton.GetLangText("2023") + num;
                            }
                            else
                            {
                                rate = LocalizationMgr.Singleton.GetLangText("2023") + date.Attr(ItemMgr.Singleton.EquipLevel[id], num);
                            }
                            break;
                        case 3:
                            if (ison == 0)
                            {
                                rate = LocalizationMgr.Singleton.GetLangText("2024") + num;
                            }
                            else
                            {
                                rate = LocalizationMgr.Singleton.GetLangText("2024") + date.Attr(ItemMgr.Singleton.EquipLevel[id], num);
                            }
                            break;
                        case 4:
                            if (ison == 0)
                            {
                                rate = LocalizationMgr.Singleton.GetLangText("2025") + num;
                            }
                            else
                            {
                                rate = LocalizationMgr.Singleton.GetLangText("2025") + date.Attr(ItemMgr.Singleton.EquipLevel[id], num);
                            }
                            break;
                        case 5:
                            rate = LocalizationMgr.Singleton.GetLangText("2026") + num + "%";
                            break;
                        case 6:
                            rate = LocalizationMgr.Singleton.GetLangText("2027") + num + "%";
                            break;
                        case 7:
                            rate = LocalizationMgr.Singleton.GetLangText("2028") + num + "%";
                            break;
                        case 8:
                            rate = LocalizationMgr.Singleton.GetLangText("2029") + num + "%";
                            break;
                        case 9:
                            rate = LocalizationMgr.Singleton.GetLangText("2030") + num + "%";
                            break;
                        case 10:
                            rate = LocalizationMgr.Singleton.GetLangText("2031") + num + "%";
                            break;
                        case 11:
                            rate = LocalizationMgr.Singleton.GetLangText("2032") + num + "%";
                            break;
                        case 12:
                            rate = LocalizationMgr.Singleton.GetLangText("2033") + num + "%";
                            break;
                        case 13:
                            rate = LocalizationMgr.Singleton.GetLangText("2034") + num + "%";
                            break;
                        case 14:
                            rate = LocalizationMgr.Singleton.GetLangText("2035") + num + "%";
                            break;
                        case 15:
                            rate = LocalizationMgr.Singleton.GetLangText("2036") + num + "%";
                            break;
                        case 16:
                            rate = LocalizationMgr.Singleton.GetLangText("2037") + num + "%";
                            break;
                        case 17:
                            rate = LocalizationMgr.Singleton.GetLangText("2038") + num + "%";
                            break;
                        case 18:
                            rate = LocalizationMgr.Singleton.GetLangText("2039") + num + "%";
                            break;
                        default:
                            rate = string.Empty;
                            break;
                    };
                    if (rate != string.Empty)
                    {
                        if (type > 4)
                        {
                            sb.AppendLine(rate);
                        }
                        else
                        {
                            sb.AppendLine(rate);
                        }

                    }
                }
                task.Result.GameObject.GetComponent<Tips>().ShowtMP(sb.ToString(), 1);
            }
        }, TaskScheduler.FromCurrentSynchronizationContext());
    }
    private void OnBackpackState(IEventMessage message)
    {
        if (_useButton != null && GameMgr.HasInstance && GameMgr.Singleton.UsesServerItems)
            _useButton.interactable = !BackpackManager.Singleton.IsBusy && !BackpackManager.Singleton.HasPendingUse;
    }
    private async UniTaskVoid UseServerItemAsync()
    {
        if (table == null || !int.TryParse(table.GetID(), out int itemId)) return;
        int version = _useViewVersion;
        long account = LoginManager.Singleton.CurrentAccountId;
        long connection = SessionNetwork.Singleton.ConnectionGeneration;
        int server = SessionNetwork.Singleton.AuthenticatedGameServerId;
        var result = await BackpackManager.Singleton.UseAsync(itemId);
        if (this == null || !isActiveAndEnabled || version != _useViewVersion ||
            account != LoginManager.Singleton.CurrentAccountId || connection != SessionNetwork.Singleton.ConnectionGeneration || server != SessionNetwork.Singleton.AuthenticatedGameServerId) return;
        if (!result.Success) { await ShowUseMessageAsync(result.Message); return; }
        List<StatTable> rewards;
        try { rewards = BackpackDisplay.CreateRewardItems(result); }
        catch (System.Exception) { await ShowUseMessageAsync("\u5956\u52b1\u5df2\u4fdd\u5b58\uff0c\u8bf7\u68c0\u67e5\u5ba2\u6237\u7aef\u7269\u54c1\u914d\u7f6e\u540e\u5237\u65b0\u80cc\u5305\u3002"); return; }
        UIMgr.Singleton.ConcealUI(nameof(ItemTips));
        if (rewards.Count > 0)
        {
            var panel = await UIMgr.Singleton.ShowUI(nameof(GeneralRewardUI));
            if (account != LoginManager.Singleton.CurrentAccountId || server != SessionNetwork.Singleton.AuthenticatedGameServerId)
            { UIMgr.Singleton.ConcealUI(nameof(GeneralRewardUI)); return; }
            panel?.GameObject.GetComponent<GeneralRewardUI>().ShowUI(rewards);
        }
        else await ShowUseMessageAsync("\u4f7f\u7528\u6210\u529f\uff0c\u5956\u52b1\u5df2\u8fbe\u4e0a\u9650\u6216\u672c\u6b21\u672a\u6389\u843d\u7269\u54c1\u3002");
        if (!result.InventorySynchronized) await ShowUseMessageAsync(result.Message);
    }
    private async UniTask ShowUseMessageAsync(string message)
    {
        var panel = await UIMgr.Singleton.ShowUI(nameof(Tips));
        panel?.GameObject.GetComponent<Tips>().ShowtMP(message, 2);
    }

    public void ShowTips(StatTable stat, int Id = 99999)
    {
        _useViewVersion++;
        Reset();
        Debug.Log(stat);


        id = Id;
        table.Write(stat);

        if (id != 99999)
        {
            UpdateSv();
            scroll.gameObject.SetActive(true);
            foreach (var item in CharacterMgr.Singleton.equipDict)
            {
                if (item.Value.GetEquipTypeNum() == id)
                {
                    string Item = "";
                    foreach (var it in item.Value.GetItemID().Split('|'))
                    {
                        foreach (var date in ItemMgr.Singleton.ItemData)
                        {
                            if (it.Split(',')[0] == date.Value.GetID())
                            {
                                Item = Item + LocalizationMgr.Singleton.GetLangText(date.Value.GetName()) + ":" + (int.Parse(it.Split(',')[1]) * (ItemMgr.Singleton.EquipLevel[id] + 1)) + "|";
                            }
                        }

                    }
                    Consumption.text = Item;
                    // Description.text = 
                }
            }
            if (ItemMgr.Singleton.EquipLevel[id] >= 100)
            {
                Consumption.gameObject.SetActive(false);
                this.transform.Find("Update").gameObject.SetActive(false);
                Consumption.gameObject.SetActive(false);
            }

            SKillName.text = "+" + ItemMgr.Singleton.EquipLevel[id].ToString();

        }
        else
        {
            this.transform.Find("Update").gameObject.SetActive(false);
            Consumption.gameObject.SetActive(false);
        }
        if (stat.GetName() != "")
        {
            this.transform.Find("Name").GetComponent<TMP_Text>().text = LocalizationMgr.Singleton.GetLangText(stat.GetName());

        }
        this.transform.Find("Image/Quantity").GetComponent<TMP_Text>().text = stat.GetStack().ToString();
        this.transform.Find("Image/Quality").GetComponent<TMP_Text>().text = LocalizationMgr.Singleton.GetLangText(stat.GetRaritvTrait());
        this.transform.Find("Image/LV").GetComponent<TMP_Text>().text = stat.GetLVRequirements().ToString();
        if (stat.GetRarity() != 0)
        {
            Icon.transform.Find("BG").gameObject.SetActive(true);
            if (stat.GetRarity() == 1)
            {
                Icon.transform.Find("BG").transform.Find("green").gameObject.SetActive(true);
                Icon.transform.Find("BG").transform.Find("blue").gameObject.SetActive(false);
                Icon.transform.Find("BG").transform.Find("purple").gameObject.SetActive(false);
                this.transform.Find("BG").transform.Find("green").gameObject.SetActive(true);
                this.transform.Find("BG").transform.Find("blue").gameObject.SetActive(false);
                this.transform.Find("BG").transform.Find("purple").gameObject.SetActive(false);
            }
            else if (stat.GetRarity() == 2)
            {
                Icon.transform.Find("BG").transform.Find("green").gameObject.SetActive(false);
                Icon.transform.Find("BG").transform.Find("blue").gameObject.SetActive(true);
                Icon.transform.Find("BG").transform.Find("purple").gameObject.SetActive(false);
                this.transform.Find("BG").transform.Find("green").gameObject.SetActive(false);
                this.transform.Find("BG").transform.Find("blue").gameObject.SetActive(true);
                this.transform.Find("BG").transform.Find("purple").gameObject.SetActive(false);
            }
            else if (stat.GetRarity() == 3)
            {
                Icon.transform.Find("BG").transform.Find("green").gameObject.SetActive(false);
                Icon.transform.Find("BG").transform.Find("blue").gameObject.SetActive(false);
                Icon.transform.Find("BG").transform.Find("purple").gameObject.SetActive(true);
                this.transform.Find("BG").transform.Find("green").gameObject.SetActive(false);
                this.transform.Find("BG").transform.Find("blue").gameObject.SetActive(false);
                this.transform.Find("BG").transform.Find("purple").gameObject.SetActive(true);
            }
        }


        if (stat.GetISBox() == 1)
        {
            if (table.GetIsUsable() == true)
            {
                this.transform.Find("ItemDescription").gameObject.SetActive(false);
                this.transform.Find("RewardPreview").gameObject.SetActive(true);
                this.transform.Find("Way").gameObject.SetActive(false);
                this.transform.Find("WaySV").gameObject.SetActive(false);
                this.transform.Find("RPSV").gameObject.SetActive(true);
                this.transform.Find("BG1").gameObject.SetActive(false);
                this.transform.Find("TMPTEXT1").gameObject.SetActive(false);
                this.transform.Find("BG2").gameObject.SetActive(false);
                this.transform.Find("TMPTEXT2").gameObject.SetActive(false);
                this.transform.Find("Button").gameObject.SetActive(true);
                this.transform.Find("equip").gameObject.SetActive(false);
                this.transform.Find("Unequip").gameObject.SetActive(false);
                this.transform.Find("Update").gameObject.SetActive(false);

                Consumption.gameObject.SetActive(false);
                if (stat.GetPropID() != "")
                {

                    foreach (var item in stat.GetPropID().Split('|'))
                    {
                        GameObject game = this.transform.Find("RPSV/RPIcon").gameObject;
                        GameObject obj = Instantiate(game, this.transform.Find("RPSV").GetComponent<ScrollRect>().content);

                        foreach (var it in ItemMgr.Singleton.dataDict)
                        {
                            if (it.Value.GetID() == item)
                            {
                                obj.GetComponent<RPIcon>().ShowRPICon(it.Value);
                            }
                        }
                        obj.gameObject.SetActive(true);
                        games1.Add(obj);


                    }
                }
            }
            else
            {
                this.transform.Find("ItemDescription").gameObject.SetActive(false);
                this.transform.Find("RewardPreview").gameObject.SetActive(true);
                this.transform.Find("Way").gameObject.SetActive(false);
                this.transform.Find("WaySV").gameObject.SetActive(false);
                this.transform.Find("RPSV").gameObject.SetActive(true);
                this.transform.Find("BG1").gameObject.SetActive(false);
                this.transform.Find("TMPTEXT1").gameObject.SetActive(false);
                this.transform.Find("BG2").gameObject.SetActive(false);
                this.transform.Find("TMPTEXT2").gameObject.SetActive(false);
                this.transform.Find("Button").gameObject.SetActive(false);
                this.transform.Find("equip").gameObject.SetActive(false);
                this.transform.Find("Unequip").gameObject.SetActive(false);
                this.transform.Find("Update").gameObject.SetActive(false);

                Consumption.gameObject.SetActive(false);
                if (stat.GetPropID() != "")
                {

                    foreach (var item in stat.GetPropID().Split('|'))
                    {
                        GameObject game = this.transform.Find("RPSV/RPIcon").gameObject;
                        GameObject obj = Instantiate(game, this.transform.Find("RPSV").GetComponent<ScrollRect>().content);

                        foreach (var it in ItemMgr.Singleton.dataDict)
                        {
                            if (it.Value.GetID() == item)
                            {
                                obj.GetComponent<RPIcon>().ShowRPICon(it.Value);
                            }
                        }
                        obj.gameObject.SetActive(true);
                        games1.Add(obj);


                    }
                }
            }


        }
        else
        {

            if (stat.GetIsUsable() == true)
            {
                this.transform.Find("ItemDescription").gameObject.SetActive(true);
                this.transform.Find("RewardPreview").gameObject.SetActive(false);
                this.transform.Find("Way").gameObject.SetActive(true);
                this.transform.Find("WaySV").gameObject.SetActive(true);
                this.transform.Find("RPSV").gameObject.SetActive(false);
                this.transform.Find("BG1").gameObject.SetActive(false);
                this.transform.Find("TMPTEXT1").gameObject.SetActive(false);
                this.transform.Find("BG2").gameObject.SetActive(true);
                this.transform.Find("TMPTEXT2").gameObject.SetActive(true);
                this.transform.Find("TMPTEXT2").GetComponent<TMP_Text>().text = LocalizationMgr.Singleton.GetLangText(stat.GetTip());
                scroll.gameObject.SetActive(false);
                if (stat.GetType(0) == 6)
                {
                    this.transform.Find("Button").gameObject.SetActive(false);
                    this.transform.Find("Way").gameObject.SetActive(false);
                    this.transform.Find("WaySV").gameObject.SetActive(false);
                    this.transform.Find("TMPTEXT2").gameObject.SetActive(false);
                    this.transform.Find("ItemDescription").gameObject.SetActive(false);
                    this.transform.Find("BG2").gameObject.SetActive(false);
                    scroll.gameObject.SetActive(true);
                    //if (stat.GetIsonUse() == true)
                    //{
                    //    UpdateSv();
                    //}
                    string rate = string.Empty;

                    foreach (var item in stat.GetRateValue().Split('|'))
                    {
                        int type = int.Parse(item.Split(',')[0]);
                        int num = int.Parse(item.Split(',')[1]);
                        int ison = 0;
                        if (item.Split(',').Length > 2)
                        {
                            ison = int.Parse(item.Split(',')[2]);
                        }
                        switch (type)
                        {
                            case 1:
                                if (ison == 0)
                                {
                                    rate = rate + "\r\n" + LocalizationMgr.Singleton.GetLangText("2022") + num;
                                }
                                else
                                {
                                    rate = rate + "\r\n" + LocalizationMgr.Singleton.GetLangText("2022") + date.Attr(ItemMgr.Singleton.EquipLevel[stat.GetEquipTypeNum()], num);
                                }

                                break;
                            case 2:
                                if (ison == 0)
                                {
                                    rate = rate + "\r\n" + LocalizationMgr.Singleton.GetLangText("2023") + num;
                                }
                                else
                                {
                                    rate = rate + "\r\n" + LocalizationMgr.Singleton.GetLangText("2023") + date.Attr(ItemMgr.Singleton.EquipLevel[stat.GetEquipTypeNum()], num);
                                }
                                break;
                            case 3:
                                if (ison == 0)
                                {
                                    rate = rate + "\r\n" + LocalizationMgr.Singleton.GetLangText("2024") + num;
                                }
                                else
                                {
                                    rate = rate + "\r\n" + LocalizationMgr.Singleton.GetLangText("2024") + date.Attr(ItemMgr.Singleton.EquipLevel[stat.GetEquipTypeNum()], num);
                                }
                                break;
                            case 4:
                                if (ison == 0)
                                {
                                    rate = rate + "\r\n" + LocalizationMgr.Singleton.GetLangText("2025") + num;
                                }
                                else
                                {
                                    rate = rate + "\r\n" + LocalizationMgr.Singleton.GetLangText("2025") + date.Attr(ItemMgr.Singleton.EquipLevel[stat.GetEquipTypeNum()], num);
                                }
                                break;
                            case 5:
                                rate = rate + "\r\n" + LocalizationMgr.Singleton.GetLangText("2026") + num + "%";
                                break;
                            case 6:
                                rate = rate + "\r\n" + LocalizationMgr.Singleton.GetLangText("2027") + num + "%";
                                break;
                            case 7:
                                rate = rate + "\r\n" + LocalizationMgr.Singleton.GetLangText("2028") + num + "%";
                                break;
                            case 8:
                                rate = rate + "\r\n" + LocalizationMgr.Singleton.GetLangText("2029") + num + "%";
                                break;
                            case 9:
                                rate = rate + "\r\n" + LocalizationMgr.Singleton.GetLangText("2030") + num + "%";
                                break;
                            case 10:
                                rate = rate + "\r\n" + LocalizationMgr.Singleton.GetLangText("2031") + num + "%";
                                break;
                            case 11:
                                rate = rate + "\r\n" + LocalizationMgr.Singleton.GetLangText("2032") + num + "%";
                                break;
                            case 12:
                                rate = rate + "\r\n" + LocalizationMgr.Singleton.GetLangText("2033") + num + "%";
                                break;
                            case 13:
                                rate = rate + "\r\n" + LocalizationMgr.Singleton.GetLangText("2034") + num + "%";
                                break;
                            case 14:
                                rate = rate + "\r\n" + LocalizationMgr.Singleton.GetLangText("2035") + num + "%";
                                break;
                            case 15:
                                rate = rate + "\r\n" + LocalizationMgr.Singleton.GetLangText("2036") + num + "%";
                                break;
                            case 16:
                                rate = rate + "\r\n" + LocalizationMgr.Singleton.GetLangText("2037") + num + "%";
                                break;
                            case 17:
                                rate = rate + "\r\n" + LocalizationMgr.Singleton.GetLangText("2038") + num + "%";
                                break;
                            case 18:
                                rate = rate + "\r\n" + LocalizationMgr.Singleton.GetLangText("2039") + num + "%";
                                break;

                            case 19:
                                foreach (var it in SkillMgr.Singleton.dataDict)
                                {
                                    if (it.Value.GetID() == item.Split(',')[1])
                                    {
                                        rate = rate + "\r\n" + LocalizationMgr.Singleton.GetLangText(it.Value.GetName());
                                        rate = rate + "\r\n" + LocalizationMgr.Singleton.GetLangText(it.Value.GetDescription());
                                    }
                                }

                                break;
                            case 20:
                                foreach (var it in CharacterMgr.Singleton.equipAdditionDict)
                                {
                                    if (it.Value.GetID() == item.Split(',')[1])
                                    {
                                        rate = rate + "\r\n" + LocalizationMgr.Singleton.GetLangText(it.Value.GetName());
                                        rate = rate + "\r\n" + LocalizationMgr.Singleton.GetLangText(it.Value.GetDescription());
                                    }
                                }
                                break;
                            default:
                                rate = string.Empty;
                                break;
                        };
                        Description.text = rate;
                    }
                    if (stat.GetIsonUse() == false)
                    {
                        this.transform.Find("equip").gameObject.SetActive(true);
                        this.transform.Find("Unequip").gameObject.SetActive(false);
                        this.transform.Find("Update").gameObject.SetActive(false);
                        Consumption.gameObject.SetActive(false);
                    }
                    else
                    {
                        this.transform.Find("equip").gameObject.SetActive(false);
                        this.transform.Find("Unequip").gameObject.SetActive(true);

                        if (id != 99999)
                        {
                            if (ItemMgr.Singleton.EquipLevel[id] >= 100)
                            {
                                this.transform.Find("Update").gameObject.SetActive(false);
                                Consumption.gameObject.SetActive(false);
                            }
                            else
                            {
                                this.transform.Find("Update").gameObject.SetActive(true);
                                Consumption.gameObject.SetActive(true);
                            }
                        }
                        else
                        {
                            this.transform.Find("Update").gameObject.SetActive(false);
                            Consumption.gameObject.SetActive(false);
                        }
                    }
                }
                else
                {
                    this.transform.Find("Button").gameObject.SetActive(true);
                    this.transform.Find("equip").gameObject.SetActive(false);
                    this.transform.Find("Unequip").gameObject.SetActive(false);
                    this.transform.Find("Update").gameObject.SetActive(false);
                    Consumption.gameObject.SetActive(false);
                }
            }
            else
            {

                this.transform.Find("ItemDescription").gameObject.SetActive(true);
                this.transform.Find("RewardPreview").gameObject.SetActive(false);
                this.transform.Find("Way").gameObject.SetActive(false);
                this.transform.Find("WaySV").gameObject.SetActive(false);
                this.transform.Find("RPSV").gameObject.SetActive(false);
                this.transform.Find("BG1").gameObject.SetActive(true);
                this.transform.Find("TMPTEXT1").gameObject.SetActive(true);
                this.transform.Find("TMPTEXT1").GetComponent<TMP_Text>().text = LocalizationMgr.Singleton.GetLangText(stat.GetTip());
                this.transform.Find("BG2").gameObject.SetActive(false);
                this.transform.Find("TMPTEXT2").gameObject.SetActive(false);
                this.transform.Find("Button").gameObject.SetActive(false);
                this.transform.Find("equip").gameObject.SetActive(false);
                this.transform.Find("Unequip").gameObject.SetActive(false);
                this.transform.Find("Update").gameObject.SetActive(false);
                Consumption.gameObject.SetActive(false);
            }
        }
        if (stat.GetApproach() != "")
        {

            foreach (var item in stat.GetApproach().Split('|'))
            {
                GameObject game = this.transform.Find("WaySV/SVIcon").gameObject;
                GameObject obj = Instantiate(game, this.transform.Find("WaySV").GetComponent<ScrollRect>().content);
                obj.gameObject.SetActive(true);
                obj.GetComponent<SVIcon>().UpdateText(item);
                games2.Add(obj);

            }
        }

        if (stat.GetStack() <= 0)
        {
            this.transform.Find("Button").gameObject.SetActive(false);
        }
        SHowIconAsync(this.transform.Find("Icon/icon").GetComponent<Image>(), stat.GetIcon());

    }
    public void UpdateSv()
    {
        Debug.Log(ItemMgr.Singleton.EquipGemSlots[id]);
        for (int i = 0; i < ItemMgr.Singleton.EquipGemSlots[id].Count; i++)
        {
            int currentIndex = i; // 循环内单独捕获一份
            GameObject obj = GameObject.Instantiate(slot.gameObject, scroll.content);
            obj.gameObject.SetActive(true);
            obj.transform.GetComponent<GemstoneSlot>().ShowTips(ItemMgr.Singleton.EquipGemSlots[id][i], i);
            Button btn = obj.transform.Find("Button").GetComponent<Button>();
            if (ItemMgr.Singleton.EquipGemSlots[id][i]==null)
            {
                btn.gameObject.SetActive(false);
            }
            else
            {
                btn.gameObject.SetActive(true);
            }
            btn.onClick.AddListener(() =>
            {
                
                UIMgr.Singleton.ConcealUI(nameof(ItemTips));
                date.GemstoneRemoval(id, currentIndex);
                new EventMessage_UpDateBag();
                date.UpdateAmplification();
                Debug.Log("点击的槽位下标：" + currentIndex);
            });
        }
    }
    public void Reset()
    {
        Icon.transform.Find("BG").transform.Find("green").gameObject.SetActive(false);
        Icon.transform.Find("BG").transform.Find("blue").gameObject.SetActive(false);
        Icon.transform.Find("BG").transform.Find("purple").gameObject.SetActive(false);
        this.transform.Find("BG").transform.Find("green").gameObject.SetActive(false);
        this.transform.Find("BG").transform.Find("blue").gameObject.SetActive(false);
        this.transform.Find("BG").transform.Find("purple").gameObject.SetActive(false);

        this.transform.Find("ItemDescription").gameObject.SetActive(false);
        this.transform.Find("RewardPreview").gameObject.SetActive(false);
        this.transform.Find("Way").gameObject.SetActive(false);
        this.transform.Find("WaySV").gameObject.SetActive(false);
        this.transform.Find("RPSV").gameObject.SetActive(false);
        this.transform.Find("BG1").gameObject.SetActive(false);
        this.transform.Find("TMPTEXT1").gameObject.SetActive(false);
        this.transform.Find("BG2").gameObject.SetActive(false);
        this.transform.Find("TMPTEXT2").gameObject.SetActive(false);
        this.transform.Find("TMPTEXT2").GetComponent<TMP_Text>().text = "";
        this.transform.Find("Button").gameObject.SetActive(false);

        if (games1.Count > 0)
        {
            for (int i = 0; i < games1.Count; i++)
            {
                GameObject.Destroy(games1[i]);
            }

            games1 = new List<GameObject>();
        }

        if (games2.Count > 0)
        {
            for (int i = 0; i < games2.Count; i++)
            {
                GameObject.Destroy(games2[i]);
            }
            games2 = new List<GameObject>();
        }
    }

    public async Task SHowIconAsync(Image space, string GetIcon)
    {
        Debug.Log(GetIcon);
        var handle = await ResourcesMgr.LoadAssetAsync<Sprite>(GetIcon);
        var asset = handle;
        var obj = asset as Sprite;

        space.sprite = obj;

    }
    // Update is called once per frame
    void Update()
    {

    }

    public void OnSHow()
    {
        gameObject.SetActive(true);
    }
}

using System;
using System.Collections.Generic;
using Il2CppInterop.Runtime.InteropTypes.Arrays;
using PlanetJem.Customization;
using PlanetJem.Input;
using PlanetJem.Localization;
using PlanetJem.UI.Hints;
using UnityEngine;

namespace Ronin.ForcedInductionUnlock;

/// <summary>
/// Conversions 菜单（ModsShopEdit）里 FORCED INDUCTION TYPE 的自建选择器。
///
/// 原版行为：选中该槽位按确认 -> ShowDemoUnavailableWarn() -> "COMING SOON"。
/// 这里在 TryConfirmCurrent 进入时接管，用游戏原生的 PartsShopPresenter / hints / 标题栏
/// 显示 4 个模式（NA / 单涡轮 / 双涡轮 / 机械增压），左右切换，确认安装，返回退出。
///
/// 该实现参考了 AllChassis 插件（nrtune.dll）对 ModsShopEdit 的接管方式，
/// 并针对 3.3.12 的 interop 接口调整。
/// </summary>
internal static class ConversionsMenu
{
    sealed class Selection
    {
        public int Index;
        public int OpenFrame;
        public string Title = "";
        public string Message;
    }

    static readonly Dictionary<IntPtr, Selection> OpenMenus = new Dictionary<IntPtr, Selection>();

    // 进入 Conversions 菜单后，把原版 "COMING SOON" 的确认替换成我们的选择器。
    // 返回 true 表示已接管；false 表示不是强制进气槽位，交回原版。
    internal static bool Open(ModsShopEdit menu)
    {
        if (menu == null) return false;
        if (OpenMenus.ContainsKey(menu.Pointer)) return true; // 已经打开，勿重置选择

        customization_storageUI_element slot = null;
        try { slot = menu.CurrentSlot(); }
        catch (Exception e)
        {
            Log.Once("openSlot", "[fi] CurrentSlot() failed: " + e.Message);
            return false;
        }

        if (slot == null || slot.element_categoryType != customization_storageUI_element.Element_CategoryType._engForcedInduction)
            return false;

        CarLocalCustom car = null;
        try { car = menu.car_; } catch { }
        CarData data = null;
        try { data = car != null ? car.carData : null; } catch { }
        if (data == null)
        {
            Log.Warn("[fi] FORCED INDUCTION slot confirmed, but there is no editable car/CarData; ignoring.");
            return true; // 吞掉这次确认，避免弹原版的 COMING SOON
        }

        CarData.InductionType currentMode = CarData.InductionType.NA;
        try { currentMode = data.inductionType; } catch { }
        var allowed = Induction.GetAllowedModes(car, out bool allowedKnown, out string allowedSource);
        bool allowAll = Plugin.AllowAllInductionModes.Value;
        bool currentSupported = Induction.ContainsMode(allowed, currentMode);
        bool twinEmulActive = currentMode == CarData.InductionType.TURBO
            && TwinEmulation.IsMarked(data)
            && Plugin.EmulateTwinTurbo.Value
            && !allowAll
            && !Induction.ContainsMode(allowed, CarData.InductionType.TURBO_TWIN)
            && Induction.ContainsMode(allowed, CarData.InductionType.TURBO);

        int index = Induction.IndexOf(currentMode);
        if (twinEmulActive) index = Induction.IndexOf(CarData.InductionType.TURBO_TWIN);

        IGarageShopHost host = null;
        customization_storageUI ui = null;
        try
        {
            host = menu.host_;
            ui = host != null ? host.StorageUI : null;
        }
        catch { }

        var sel = new Selection
        {
            Index = Mathf.Clamp(index, 0, Induction.Modes.Length - 1),
            OpenFrame = Time.frameCount,
        };
        try { sel.Title = ui != null && ui.ui_mainTitle != null ? (ui.ui_mainTitle.Text ?? "") : ""; } catch { }

        OpenMenus[menu.Pointer] = sel;
        try { host?.PlayUiConfirm(); } catch { }

        string allowedLabel = Induction.AllowedLabel(allowed) + (allowedKnown ? "" : " (fallback)");
        Log.Info($"[fi] Conversions -> FORCED INDUCTION selector opened (current={currentMode}{(twinEmulActive ? " [emulated twin]" : "")}, allowed={allowedLabel}, source={allowedSource}, allowAll={allowAll}, emulTwin={Plugin.EmulateTwinTurbo.Value}, car={DescribeCar(car)}).");
        if (!currentSupported && !twinEmulActive)
        {
            if (allowAll)
                Log.Info($"[fi] note: current inductionType {currentMode} is NOT in engine allowed={allowedLabel}; AllowAllInductionModes=true so it stays selectable/installed (allowed list is hint only).");
            else
                Log.Warn($"[fi] current inductionType {currentMode} is NOT in engine allowed={allowedLabel}; selector will show UNAVAILABLE for it; choose NA / SINGLE TURBO to recover.");
        }
        if (Plugin.ApplyDiagnostics.Value)
            Log.Info("[fi] " + ApplyDiag.Snapshot(car, "menu open", true));
        Show(menu);
        return true;
    }

    // 每帧在 ModsShopEdit.Tick 的 Prefix 里调用。返回 true 表示菜单处于接管状态。
    internal static bool Tick(ModsShopEdit menu)
    {
        if (menu == null) return false;

        if (!OpenMenus.TryGetValue(menu.Pointer, out var sel))
        {
            // 兜底：即使原版确认没有走 TryConfirmCurrent，只要在 Conversions 菜单里
            // 选中 FORCED INDUCTION TYPE 槽位并按下确认，就在 Tick 层直接接管。
            return TryOpenFromTick(menu);
        }

        bool active = false, exiting = false;
        CarLocalCustom car = null;
        try
        {
            active = menu.active_;
            exiting = menu.exiting_;
            car = menu.car_;
        }
        catch { }

        if (!active || exiting || car == null)
        {
            Close(menu);
            return false;
        }

        // 打开当帧不处理输入，避免同一次确认按键立刻再次触发。
        if (sel.OpenFrame == Time.frameCount) return true;

        bool warn = false;
        try { warn = UIHints.IsWarnActive; } catch { }
        if (warn) return true;

        IGarageShopHost host = null;
        try { host = menu.host_; } catch { }

        // 返回：回到 Conversions 列表。
        if (GameInput.Released(InputActionId.NavCancel))
        {
            Close(menu);
            try { menu.RefreshCategoryUi(false); } catch { }
            try { menu.RefreshHints(); } catch { }
            try { menu.ArmNavSuppress(); } catch { }
            try { host?.PlayUiBack(); } catch { }
            Log.Debug("[fi] Conversions selector closed (back).");
            return true;
        }

        // 左右切换模式。
        bool left = GameInput.Released(InputActionId.NavLeft);
        bool right = GameInput.Released(InputActionId.NavRight);
        if (left || right)
        {
            int dir = right ? 1 : -1;
            sel.Index = Mathf.Clamp(sel.Index + dir, 0, Induction.Modes.Length - 1);
            sel.Message = null;
            try { host?.PlayUiPress(); } catch { }
            Show(menu);
            return true;
        }

        // 确认安装。
        if (GameInput.Released(InputActionId.NavConfirm))
        {
            TryInstall(menu, sel, host);
            Show(menu);
            return true;
        }

        return true;
    }

    // Tick 层的兜底入口：不依赖原版 TryConfirmCurrent 是否被调用。
    // 先判断确认键，平时不调用任何游戏字段/method，尽量减少对原版 Tick 的侵入。
    static bool TryOpenFromTick(ModsShopEdit menu)
    {
        if (!Plugin.TakeOverForcedInductionSlot.Value || !Plugin.InterceptConfirmInTick.Value) return false;
        try
        {
            if (!GameInput.Released(InputActionId.NavConfirm)) return false;

            if (!menu.active_ || menu.exiting_) return false;
            if (Time.frameCount < menu.ignoreNavUntilFrame_) return false;
            try { if (menu.IsNavSuppressed()) return false; } catch { }

            bool warn = false;
            try { warn = UIHints.IsWarnActive; } catch { }
            if (warn) return false;

            customization_storageUI_element slot = menu.CurrentSlot();
            if (slot == null || slot.element_categoryType != customization_storageUI_element.Element_CategoryType._engForcedInduction)
                return false;

            Log.Once("tickConfirm", "[fi] intercepted NavConfirm on FORCED INDUCTION slot in ModsShopEdit.Tick (fallback path).");
            return Open(menu);
        }
        catch (Exception e)
        {
            Log.Once("tickFallbackErr", "[fi] Tick fallback failed: " + e.Message);
            return false;
        }
    }

    internal static void Close(ModsShopEdit menu)
    {
        if (menu == null) return;
        if (!OpenMenus.TryGetValue(menu.Pointer, out var sel)) return;
        OpenMenus.Remove(menu.Pointer);

        try
        {
            var host = menu.host_;
            var ui = host != null ? host.StorageUI : null;
            if (ui != null && ui.ui_mainTitle != null)
                ui.ui_mainTitle.SetText(sel.Title ?? "");
            if (host != null)
                new PartsShopPresenter(host).ResetAuxChrome();
        }
        catch (Exception e)
        {
            Log.Once("close", "[fi] Conversions menu Close failed: " + e.Message);
        }
    }

    // 解析某个选项是否可选：
    //   v3.2 AllowAllInductionModes=true -> 4 种模式全部可选，actualMode = selected（引擎允许列表只作日志/提示；
    //        F131 选 TWIN 实际写 TURBO_TWIN、选 SUPERCHARGER 实际写 SUPERCHARGE，不再映射成 TURBO）
    //   AllowAll=false 时：引擎允许列表包含该模式 -> 正常可选，actualMode = selected
    //   引擎不支持 TURBO_TWIN 但支持 TURBO，且 EmulateTwinTurbo=true -> 模拟双涡轮：
    //       actualMode = TURBO（只写引擎支持的枚举），再按倍率放大功率
    static bool ResolveMode(
        CarData.InductionType selected,
        CarData.InductionType[] allowed,
        out CarData.InductionType actualMode,
        out bool emulated)
    {
        actualMode = selected;
        emulated = false;
        if (Plugin.AllowAllInductionModes.Value) return true;
        if (Induction.ContainsMode(allowed, selected)) return true;
        if (selected == CarData.InductionType.TURBO_TWIN
            && Plugin.EmulateTwinTurbo.Value
            && Induction.ContainsMode(allowed, CarData.InductionType.TURBO))
        {
            actualMode = CarData.InductionType.TURBO;
            emulated = true;
            return true;
        }
        return false;
    }

    static bool IsInstalledFor(CarData data, CarData.InductionType selected, bool emulated)
    {
        if (data == null) return false;
        try
        {
            var actual = data.inductionType;
            if (emulated)
                return actual == CarData.InductionType.TURBO && TwinEmulation.IsMarked(data);
            if (selected == CarData.InductionType.TURBO)
                return actual == CarData.InductionType.TURBO && !TwinEmulation.IsMarked(data);
            return actual == selected;
        }
        catch { return false; }
    }

    static string EmulMultText()
    {
        try { return Plugin.EmulateTwinMultiplier.Value.ToString("0.##", System.Globalization.CultureInfo.InvariantCulture); }
        catch { return "1.25"; }
    }

    static void TryInstall(ModsShopEdit menu, Selection sel, IGarageShopHost host)
    {
        CarLocalCustom car = null;
        CarData data = null;
        try
        {
            car = menu.car_;
            data = car != null ? car.carData : null;
        }
        catch { }

        if (data == null)
        {
            sel.Message = "NO CAR";
            return;
        }

        var selected = Induction.Modes[sel.Index];
        var allowed = Induction.GetAllowedModes(car, out bool allowedKnown, out string allowedSource);
        string allowedLabel = Induction.AllowedLabel(allowed) + (allowedKnown ? "" : " (fallback)");
        bool available = ResolveMode(selected, allowed, out var actualMode, out bool emulated);

        if (Plugin.AllowAllInductionModes.Value && !Induction.ContainsMode(allowed, selected))
            Log.Info($"[fi] note: selected {selected} is NOT in engine allowed={allowedLabel}; AllowAllInductionModes=true, install/refresh is allowed (engine list is hint only; actualMode={actualMode}).");

        if (!available)
        {
            sel.Message = "UNAVAILABLE";
            Log.Info($"[fi] cannot install {selected}: not in engine allowed={allowedLabel} (source={allowedSource}, EmulateTwinTurbo={Plugin.EmulateTwinTurbo.Value}).");
            try { host?.PlayUiBack(); } catch { }
            return;
        }

        bool installed = IsInstalledFor(data, selected, emulated);
        string optionLabel = emulated ? $"{selected} (emulated as {actualMode} x{EmulMultText()})" : selected.ToString();

        if (installed)
        {
            // 已经是当前模式（v2/v3）：重新执行 apply 序列，修复等级/功率/零件状态。
            sel.Message = null;
            Log.Info($"[fi] re-applying/refreshing {optionLabel} on {DescribeCar(car)}.");
            string rerr = Induction.Apply(car, actualMode, true, emulated);
            if (rerr != null)
            {
                Log.Warn($"[fi] refresh {optionLabel} failed: {rerr}");
                sel.Message = "REFRESH FAILED";
                try { host?.PlayUiBack(); } catch { }
                return;
            }
            try { host?.PlayPartInstallSound(); } catch { }
            try { host?.PlayUiConfirm(); } catch { }
            return;
        }

        // 收费模式（默认 FreeInstall=true 不收费）。价格对齐 REDUX（模拟双涡轮按 TWIN TURBO 价格）。
        if (!Plugin.FreeInstall.Value)
        {
            int cost = Induction.PriceOf(selected);
            bool canAfford = false;
            try { canAfford = host != null && host.CanAfford(cost); } catch { }
            if (!canAfford)
            {
                sel.Message = "INSUFFICIENT FUNDS";
                try { host?.PlayUiBack(); } catch { }
                return;
            }
            bool paid = false;
            try { paid = host.TryDebit(cost); } catch { }
            if (!paid)
            {
                sel.Message = "INSUFFICIENT FUNDS";
                try { host?.PlayUiBack(); } catch { }
                return;
            }
            try { host.PlayMoneyDebitAnim(cost); } catch { }
        }

        string err = Induction.Apply(car, actualMode, false, emulated);
        if (err != null)
        {
            Log.Warn($"[fi] install {optionLabel} failed: {err}");
            sel.Message = "INSTALL FAILED";
            try { host?.PlayUiBack(); } catch { }
            return;
        }

        sel.Message = null;
        try { host?.PlayPartInstallSound(); } catch { }
        try { host?.PlayUiConfirm(); } catch { }

        Log.Info($"[fi] installed forced induction: {optionLabel} on {DescribeCar(car)} (charged={!Plugin.FreeInstall.Value}, price={(Plugin.FreeInstall.Value ? 0 : Induction.PriceOf(selected))}, engineAllowed={allowedLabel}).");
    }

    static void Show(ModsShopEdit menu)
    {
        if (!OpenMenus.TryGetValue(menu.Pointer, out var sel)) return;

        IGarageShopHost host = null;
        customization_storageUI ui = null;
        CarLocalCustom car = null;
        CarData data = null;
        try
        {
            host = menu.host_;
            ui = host != null ? host.StorageUI : null;
            car = menu.car_;
            data = car != null ? car.carData : null;
        }
        catch { }

        if (ui == null) return;

        int index = Mathf.Clamp(sel.Index, 0, Induction.Modes.Length - 1);
        sel.Index = index;

        var selected = Induction.Modes[index];
        var allowed = Induction.GetAllowedModes(car, out bool allowedKnown, out string allowedSource);
        bool available = ResolveMode(selected, allowed, out var actualMode, out bool emulated);
        bool installed = available && IsInstalledFor(data, selected, emulated);

        if (Plugin.AllowAllInductionModes.Value && !Induction.ContainsMode(allowed, selected))
            Log.Once("allowAllHint_" + selected,
                $"[fi] selector hint: {selected} is NOT in engine allowed={Induction.AllowedLabel(allowed)}; AllowAllInductionModes=true so it is selectable/installable (allowed list is hint only).");

        // 标题：FORCED INDUCTION TYPE（优先走游戏本地化 key，失败则退回字面量）
        try
        {
            if (ui.ui_mainTitle != null)
            {
                string title = "FORCED INDUCTION TYPE";
                try
                {
                    string loc = (string)PlanetJem.Localization.Locale.storage_ui_engine_forced_induction;
                    if (!string.IsNullOrEmpty(loc)) title = loc;
                }
                catch { }
                ui.ui_mainTitle.SetText(title);
            }
        }
        catch (Exception e) { Log.Once("title", "[fi] set main title failed: " + e.Message); }

        // 选项 + 左右箭头 + 当前索引/总数
        try
        {
            var presenter = new PartsShopPresenter(host);
            presenter.SetSelection(Induction.Labels[index], index, Induction.Modes.Length);
            presenter.SetNavArrows(index, Induction.Modes.Length);
        }
        catch (Exception e) { Log.Once("selection", "[fi] PartsShopPresenter selection failed: " + e.Message); }

        // 原生选择器接管后清掉原版 COMING SOON 大字（如果还存在）。
        if (Plugin.ClearComingSoonWarning.Value)
        {
            try
            {
                if (ui.ui_warningBig != null) ui.ui_warningBig.SetText("");
            }
            catch (Exception e) { Log.Once("warning", "[fi] clear ui_warningBig failed: " + e.Message); }
        }

        // 状态行：
        //   不可用 -> UNAVAILABLE
        //   已安装 -> INSTALLED / INSTALLED (EMULATED)
        //   模拟双涡轮未安装 -> EMULATED x1.25（或价格 + EMULATED）
        //   其它 -> 错误信息 / 价格 / FREE
        try
        {
            var aux = new PartsShopPresenter(host);
            aux.ResetAuxChrome();

            string status;
            if (!available)
                status = "UNAVAILABLE";
            else if (installed)
                status = emulated ? "INSTALLED (EMULATED)" : "INSTALLED";
            else if (!string.IsNullOrEmpty(sel.Message))
                status = sel.Message;
            else if (emulated)
                status = Plugin.FreeInstall.Value
                    ? $"EMULATED x{EmulMultText()}"
                    : $"{Induction.PriceOf(selected).ToString("#,##0")} (EMULATED x{EmulMultText()})";
            else if (!Plugin.FreeInstall.Value)
                status = Induction.PriceOf(selected).ToString("#,##0");
            else
                status = "FREE";

            if (status != null) aux.SetPartStatus(status);
        }
        catch (Exception e) { Log.Once("status", "[fi] status chrome failed: " + e.Message); }

        // 底部按键提示：不可用模式不显示 INSTALL/REFRESH
        if (Plugin.MenuHints.Value)
        {
            try
            {
                if (menu.hints_ != null)
                {
                    var actions = new List<UIHintAction>();
                    actions.Add(new UIHintAction("SELECT", InputActionId.NavLeft, InputActionId.NavRight, InputTrigger.Released));
                    if (available)
                        actions.Add(new UIHintAction(installed ? "REFRESH" : "INSTALL", InputActionId.NavConfirm, InputTrigger.Released));
                    actions.Add(new UIHintAction("BACK", InputActionId.NavCancel, InputTrigger.Released));

                    var arr = new Il2CppReferenceArray<UIHintAction>(actions.ToArray());
                    menu.hints_.Show(arr);
                }
            }
            catch (Exception e) { Log.Once("hints", "[fi] hints update failed: " + e.Message); }
        }

        // 刷新车库界面里的马力/扭矩等数据。
        if (Plugin.MenuStatsRefresh.Value)
        {
            try
            {
                ui.getPlayer_originalLevels();
                ui.getPlayer_shoppingCartLevels();
                ui.updateCarSpec(false);
            }
            catch (Exception e) { Log.Once("refreshStats", "[fi] updateCarSpec refresh failed: " + e.Message); }
        }

        // updateCarSpec 之后再次清一次，避免原版提示被界面刷新重新写回。
        if (Plugin.ClearComingSoonWarning.Value)
        {
            try
            {
                if (ui.ui_warningBig != null) ui.ui_warningBig.SetText("");
            }
            catch { }
        }
    }

    static string SafeMode(CarData data)
    {
        try { return data.inductionType.ToString(); } catch { return "?"; }
    }

    static string DescribeCar(CarLocalCustom car)
    {
        if (car == null) return "null";
        try
        {
            string name = "";
            try { name = car.carName ?? ""; } catch { }
            int id = -1;
            try { id = car.carLocal_saveID; } catch { }
            return string.IsNullOrEmpty(name) ? $"saveID={id}" : $"{name} (saveID={id})";
        }
        catch { return "?"; }
    }
}

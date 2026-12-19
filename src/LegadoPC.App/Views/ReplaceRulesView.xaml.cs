using System.IO;
using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Controls;
using LegadoPC.App.Services;
using LegadoPC.Core.Models;
using Microsoft.Win32;
using Newtonsoft.Json;

namespace LegadoPC.App.Views;

public partial class ReplaceRulesView : UserControl, INavigationAware
{
    public sealed class RuleVm
    {
        public ReplaceRule Rule { get; }
        public RuleVm(ReplaceRule rule) { Rule = rule; }
        public string Name => string.IsNullOrWhiteSpace(Rule.name) ? "未命名规则" : Rule.name;
        public bool Enabled => Rule.isEnabled;
        public string GroupText => Rule.group ?? "";
        public Visibility GroupVisibility => string.IsNullOrWhiteSpace(Rule.group) ? Visibility.Collapsed : Visibility.Visible;
        public string ModeText => Rule.isRegex ? "正则" : "普通文本";
        public string ScopeText
        {
            get
            {
                var parts = new List<string>();
                if (!string.IsNullOrWhiteSpace(Rule.scope)) parts.Add("限定范围");
                if (Rule.scopeTitle) parts.Add("标题");
                if (Rule.scopeContent) parts.Add("正文");
                if (!string.IsNullOrWhiteSpace(Rule.excludeScope)) parts.Add("排除范围");
                return parts.Count > 0 ? string.Join(" + ", parts) : "未勾选作用范围";
            }
        }
        public Visibility ScopeVisibility => Visibility.Visible;
        public Visibility DisabledVisibility => Rule.isEnabled ? Visibility.Collapsed : Visibility.Visible;
        public string PatternLine
        {
            get
            {
                var pattern = Rule.pattern.Replace("\n", "\\n").Replace("\r", "");
                var repl = Rule.replacement.Replace("\n", "\\n").Replace("\r", "");
                if (pattern.Length > 70) pattern = pattern[..70] + "…";
                if (repl.Length > 40) repl = repl[..40] + "…";
                return $"“{pattern}”  →  “{repl}”";
            }
        }
    }

    private readonly ObservableCollection<RuleVm> _shown = new();

    public ReplaceRulesView()
    {
        InitializeComponent();
        RuleItems.ItemsSource = _shown;
    }

    public void OnNavigatedTo() => Reload();

    private void Reload()
    {
        ApplyFilter();
    }

    private void ApplyFilter()
    {
        var all = AppServices.Store.ReplaceRules.OrderBy(r => r.order).ThenBy(r => r.id).ToList();
        var keyword = FilterBox.Text?.Trim() ?? "";
        IEnumerable<ReplaceRule> query = all;
        if (keyword.Length > 0)
        {
            query = query.Where(r =>
                (r.name ?? "").Contains(keyword, StringComparison.OrdinalIgnoreCase) ||
                (r.group ?? "").Contains(keyword, StringComparison.OrdinalIgnoreCase) ||
                (r.pattern ?? "").Contains(keyword, StringComparison.OrdinalIgnoreCase) ||
                (r.replacement ?? "").Contains(keyword, StringComparison.OrdinalIgnoreCase));
        }
        _shown.Clear();
        foreach (var r in query) _shown.Add(new RuleVm(r));
        var enabled = all.Count(r => r.isEnabled);
        SubtitleText.Text = all.Count == 0
            ? "通过正则或普通文本替换，自动清理正文与标题中的广告、推广语和乱码"
            : $"共 {all.Count} 条规则 · 已启用 {enabled} 条 · 阅读时按顺序应用于标题与正文";
        EmptyState.Visibility = all.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        FilterEmptyState.Visibility = all.Count > 0 && _shown.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        CountText.Text = all.Count > 0 ? $"显示 {_shown.Count} / {all.Count}" : "";
    }

    private void Filter_Changed(object sender, TextChangedEventArgs e) { if (IsLoaded) ApplyFilter(); }

    private void ToggleEnable_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement fe && fe.DataContext is RuleVm vm)
        {
            vm.Rule.isEnabled = !vm.Rule.isEnabled;
            AppServices.Store.SaveReplaceRules();
            ApplyFilter();
            MainWindow.Instance?.Toast(vm.Rule.isEnabled ? $"已启用：{vm.Name}" : $"已停用：{vm.Name}");
        }
    }

    private void New_Click(object sender, RoutedEventArgs e)
    {
        var win = new ReplaceRuleEditWindow(null) { Owner = Window.GetWindow(this) };
        win.ShowDialog();
        if (win.Saved) ApplyFilter();
    }

    private void Edit_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement fe && fe.Tag is RuleVm vm)
        {
            var win = new ReplaceRuleEditWindow(vm.Rule) { Owner = Window.GetWindow(this) };
            win.ShowDialog();
            if (win.Saved) ApplyFilter();
        }
    }

    private void Delete_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement fe || fe.Tag is not RuleVm vm) return;
        if (!UiUtil.Confirm(Window.GetWindow(this), $"确定删除替换规则“{vm.Name}”吗？", "删除规则")) return;
        AppServices.Store.RemoveReplaceRule(vm.Rule.id);
        ApplyFilter();
        MainWindow.Instance?.Toast("已删除替换规则");
    }

    private void Import_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new OpenFileDialog { Title = "导入替换规则", Filter = "JSON 文件 (*.json;*.txt)|*.json;*.txt|所有文件 (*.*)|*.*" };
        if (dlg.ShowDialog(Window.GetWindow(this)) != true) return;
        try
        {
            var text = File.ReadAllText(dlg.FileName);
            var list = ParseRules(text, out var errors);
            if (list.Count == 0)
            {
                UiUtil.ShowInfo(Window.GetWindow(this), "未能解析出替换规则。" + (errors.Count > 0 ? "\n" + string.Join("\n", errors.Take(5)) : ""), "导入规则");
                return;
            }
            var added = 0;
            var updated = 0;
            foreach (var rule in list)
            {
                var existing = AppServices.Store.ReplaceRules.FirstOrDefault(r => r.id == rule.id);
                if (existing != null) { AppServices.Store.ReplaceRules[AppServices.Store.ReplaceRules.IndexOf(existing)] = rule; updated++; }
                else { AppServices.Store.ReplaceRules.Add(rule); added++; }
            }
            AppServices.Store.SaveReplaceRules();
            ApplyFilter();
            MainWindow.Instance?.Toast($"导入 {list.Count} 条规则：新增 {added}，更新 {updated}");
            if (errors.Count > 0) UiUtil.ShowInfo(Window.GetWindow(this), string.Join("\n", errors.Take(8)), "部分规则解析失败");
        }
        catch (Exception ex)
        {
            UiUtil.ShowInfo(Window.GetWindow(this), "导入失败：" + ex.Message);
        }
    }

    private static List<ReplaceRule> ParseRules(string text, out List<string> errors)
    {
        errors = new List<string>();
        var result = new List<ReplaceRule>();
        try
        {
            var token = Newtonsoft.Json.Linq.JToken.Parse(text);
            IEnumerable<Newtonsoft.Json.Linq.JToken> items = token is Newtonsoft.Json.Linq.JArray arr ? arr : new[] { token };
            var serializer = JsonSerializer.Create(LegadoPC.Core.Models.Settings.DefaultSettings);
            foreach (var item in items)
            {
                try
                {
                    var rule = item.ToObject<ReplaceRule>(serializer);
                    if (rule == null || string.IsNullOrEmpty(rule.pattern)) { errors.Add("规则缺少 pattern，已跳过"); continue; }
                    if (rule.id == 0) rule.id = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
                    result.Add(rule);
                }
                catch (Exception ex) { errors.Add(ex.Message); }
            }
        }
        catch (Exception ex) { errors.Add(ex.Message); }
        return result;
    }

    private void Export_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new SaveFileDialog { Title = "导出替换规则", Filter = "JSON 文件 (*.json)|*.json", FileName = "替换规则.json" };
        if (dlg.ShowDialog(Window.GetWindow(this)) != true) return;
        try
        {
            File.WriteAllText(dlg.FileName, JsonConvert.SerializeObject(AppServices.Store.ReplaceRules, Formatting.Indented, LegadoPC.Core.Models.Settings.DefaultSettings), new System.Text.UTF8Encoding(false));
            MainWindow.Instance?.Toast($"已导出 {AppServices.Store.ReplaceRules.Count} 条替换规则");
        }
        catch (Exception ex)
        {
            UiUtil.ShowInfo(Window.GetWindow(this), "导出失败：" + ex.Message);
        }
    }
}

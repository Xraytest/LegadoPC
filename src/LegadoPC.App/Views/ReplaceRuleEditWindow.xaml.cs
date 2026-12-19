using System.Windows;
using LegadoPC.App.Services;
using LegadoPC.Core.Models;
using LegadoPC.Core.Services;

namespace LegadoPC.App.Views;

public partial class ReplaceRuleEditWindow : Window
{
    private readonly ReplaceRule? _original;
    public bool Saved { get; private set; }

    public ReplaceRuleEditWindow(ReplaceRule? rule)
    {
        InitializeComponent();
        _original = rule;
        if (rule != null)
        {
            HeaderTitle.Text = "编辑替换规则";
            Title = "编辑替换规则 · " + (string.IsNullOrWhiteSpace(rule.name) ? "未命名" : rule.name);
            NameBox.Text = rule.name;
            GroupBox.Text = rule.group ?? "";
            PatternBox.Text = rule.pattern;
            ReplacementBox.Text = rule.replacement;
            RegexCheck.IsChecked = rule.isRegex;
            TitleCheck.IsChecked = rule.scopeTitle;
            ContentCheck.IsChecked = rule.scopeContent;
            ScopeBox.Text = rule.scope ?? "";
            ExcludeBox.Text = rule.excludeScope ?? "";
            EnabledCheck.IsChecked = rule.isEnabled;
        }
        else
        {
            RegexCheck.IsChecked = true;
            ContentCheck.IsChecked = true;
            EnabledCheck.IsChecked = true;
        }
    }

    private bool TryBuild(out ReplaceRule rule, out string error)
    {
        rule = null!;
        error = "";
        var pattern = PatternBox.Text ?? "";
        if (pattern.Length == 0)
        {
            error = "匹配内容不能为空";
            return false;
        }
        var isRegex = RegexCheck.IsChecked == true;
        if (isRegex)
        {
            try { _ = new System.Text.RegularExpressions.Regex(pattern); }
            catch (Exception ex)
            {
                error = "正则表达式语法错误：" + ex.Message;
                return false;
            }
        }
        rule = new ReplaceRule
        {
            id = _original?.id ?? DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
            name = NameBox.Text.Trim(),
            group = string.IsNullOrWhiteSpace(GroupBox.Text) ? null : GroupBox.Text.Trim(),
            pattern = pattern,
            replacement = ReplacementBox.Text ?? "",
            isRegex = isRegex,
            scopeTitle = TitleCheck.IsChecked == true,
            scopeContent = ContentCheck.IsChecked == true,
            scope = string.IsNullOrWhiteSpace(ScopeBox.Text) ? null : ScopeBox.Text.Trim(),
            excludeScope = string.IsNullOrWhiteSpace(ExcludeBox.Text) ? null : ExcludeBox.Text.Trim(),
            isEnabled = EnabledCheck.IsChecked == true,
            order = _original?.order ?? 0,
        };
        if (!rule.isValid())
        {
            error = "规则无效：请检查正则表达式（不能以单个 | 结尾）";
            return false;
        }
        return true;
    }

    internal void TestForTest() => Test_Click(this, new RoutedEventArgs());
    internal string TestOutputForTest => TestOutputBox.Text;
    internal bool SaveForTest() => SaveRuleInternal();

    private void Test_Click(object sender, RoutedEventArgs e)
    {
        if (!TryBuild(out var rule, out var error))
        {
            ErrorText.Text = error;
            TestOutputBox.Text = "";
            return;
        }
        ErrorText.Text = "";
        var input = TestInputBox.Text ?? "";
        var output = ReplaceProcessor.Apply(input, new[] { rule });
        TestOutputBox.Text = output;
        TestInfo.Text = input == output ? "未发生替换（没有匹配项）" : $"已替换 · {input.Length} 字 → {output.Length} 字";
    }

    private void Save_Click(object sender, RoutedEventArgs e)
    {
        if (SaveRuleInternal())
        {
            DialogResult = true;
            Close();
        }
    }

    private bool SaveRuleInternal()
    {
        if (!TryBuild(out var rule, out var error))
        {
            ErrorText.Text = error;
            return false;
        }
        if (string.IsNullOrWhiteSpace(rule.name))
        {
            rule.name = rule.pattern.Length > 18 ? rule.pattern[..18] + "…" : rule.pattern;
        }
        AppServices.Store.UpsertReplaceRule(rule);
        Saved = true;
        return true;
    }
}

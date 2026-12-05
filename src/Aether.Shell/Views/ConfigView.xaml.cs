using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using Aether.Core.Config;
using Aether.Core.Protocols;
using Aether.Foundation;

namespace Aether.Shell.Views
{
    /// <summary>
    /// 按 protocol.json 的 config.schema 动态生成配置界面。
    ///
    /// 为什么不用每个协议手写 XAML（docs/09 §C-3）：
    ///   26 条指令的配置面基本就是 4 种控件。手写意味着新增一个声明式模块要
    ///   改主程序 + 发版；生成意味着模块作者只写 schema，界面自动就有了。
    ///
    /// 控件类型映射：
    ///   string              → 文本框
    ///   integer / number    → 数字框（有 minimum+maximum 时并排一个滑块）
    ///   boolean             → 开关（Control.CheckBox.Switch）
    ///   enum                → 下拉框
    ///   array               → 多行文本框（JSON 文本，数组不做逐项控件）
    ///   object              → 分组卡片，递归
    ///
    /// 这个类只依赖 Aether.Core —— 反向不成立：Core 不引用 WPF。
    /// </summary>
    public partial class ConfigView : UserControl
    {
        private readonly string _protocolId;
        private readonly ProtocolManifest _manifest;
        private readonly IContext _ctx;

        private ConfigSchema _schema;
        private List<SchemaIssue> _schemaIssues = new List<SchemaIssue>();

        /// <summary>字段 → 取值器。保存时按 schema 遍历字段，逐个问控件要值。</summary>
        private readonly Dictionary<ConfigField, Func<object>> _getters =
            new Dictionary<ConfigField, Func<object>>();

        /// <summary>滑块与数字框互相回写时防止递归触发。</summary>
        private bool _syncing;

        private readonly List<string> _lastErrors = new List<string>();

        // ---------------------------------------------------------------- 构造

        /// <summary>XAML 加载需要无参构造。不绑定协议时界面显示"未绑定"。</summary>
        public ConfigView()
        {
            InitializeComponent();
            Render();
        }

        public ConfigView(string protocolId, ProtocolManifest manifest, IContext ctx)
        {
            InitializeComponent();

            _protocolId = protocolId ?? string.Empty;
            _manifest = manifest;
            _ctx = ctx;

            Reload();

            // 保存/恢复按钮的 Click 在 XAML 里已绑定，这里只补"无上下文就禁用"
            if (_ctx == null)
            {
                SaveButton.IsEnabled = false;
                ResetButton.IsEnabled = false;
            }
        }

        /// <summary>
        /// 宿主挂载入口。没有 schema 的协议返回 null —— 调用方据此决定
        /// 显示协议自带视图还是"无需配置"占位。
        /// </summary>
        public static ConfigView For(ProtocolManager manager, string protocolId, IContext ctx)
        {
            var manifest = manager?.GetManifest(protocolId);
            if (manifest == null || ctx == null) return null;

            var view = new ConfigView(protocolId, manifest, ctx);
            return view.HasSchema ? view : null;
        }

        public bool HasSchema => _schema != null && _schema.Root != null;

        /// <summary>schema 自检是否通过。</summary>
        public bool SchemaOk => _schemaIssues.Count == 0;

        /// <summary>最近一次保存/校验留下的字段级错误。</summary>
        public IReadOnlyList<string> LastErrors => _lastErrors;

        // ---------------------------------------------------------------- 数据

        /// <summary>重新从 schema + 配置文件构建界面。</summary>
        public void Reload()
        {
            _getters.Clear();
            FieldHost.Children.Clear();

            if (_manifest != null)
            {
                ConfigSchema.TryLoad(_manifest.Config, _manifest.Directory,
                                     out _schema, out _schemaIssues);
            }

            if (_ctx != null && !string.IsNullOrEmpty(_protocolId))
            {
                var effective = EffectiveConfig();
                BuildFields(effective);
            }

            Render();
        }

        /// <summary>配置文件值 + schema 默认值合并后的结果，界面初值就取这个。</summary>
        public JsonElement EffectiveConfig()
        {
            if (_ctx == null || string.IsNullOrEmpty(_protocolId)) return default;

            JsonElement raw = default;
            try { raw = _ctx.Config.GetRaw(_protocolId); }
            catch { }

            return _schema == null ? raw : _schema.MergeDefaults(raw);
        }

        /// <summary>保存后的回读值（重新读盘，不走缓存）。</summary>
        public JsonElement ReadBack()
        {
            if (_ctx == null || string.IsNullOrEmpty(_protocolId)) return default;
            try { return _ctx.Config.GetRaw(_protocolId); }
            catch { return default; }
        }

        /// <summary>把当前界面值写回 ConfigStore。非法数据不落盘，只报错。</summary>
        public bool Save()
        {
            if (_ctx == null || _schema == null || string.IsNullOrEmpty(_protocolId))
                return false;

            try
            {
                var payload = BuildPayload();

                var check = SchemaValidator.Check(_schema, payload);
                if (!check.Ok)
                {
                    ShowIssues(check.Issues.Select(i => i.Describe()).ToList(), "数据不符合 schema");
                    return false;
                }

                var ok = _ctx.Config.Set(_protocolId, payload);
                if (!ok)
                {
                    StatusText.Text = "保存失败：写盘被拒";
                    return false;
                }

                ShowIssues(Array.Empty<string>().ToList(), null);
                StatusText.Text = "已保存 · " + DateTime.Now.ToString("HH:mm:ss", CultureInfo.InvariantCulture) +
                                  "（" + CountLeaf(_schema.Root) + " 个字段）";
                return true;
            }
            catch (Exception ex)
            {
                StatusText.Text = "保存失败：" + ex.Message;
                return false;
            }
        }

        /// <summary>把配置恢复成 schema 的默认值。</summary>
        public bool ResetToDefaults()
        {
            if (_ctx == null || _schema == null || string.IsNullOrEmpty(_protocolId))
                return false;

            try
            {
                var ok = _ctx.Config.Set(_protocolId, _schema.BuildDefaults());
                StatusText.Text = ok ? "已恢复默认" : "恢复默认失败";
                if (ok) Reload();
                return ok;
            }
            catch (Exception ex)
            {
                StatusText.Text = "恢复默认失败：" + ex.Message;
                return false;
            }
        }

        // ---------------------------------------------------------------- 渲染

        private void Render()
        {
            // 不再设置大标题：MainWindow 的协议标题区已经显示过协议名，
            // 这里重复一遍只会白占内容区高度（小窗口下尤其明显）。
            if (_manifest == null)
            {
                SubtitleText.Text = "未绑定协议；用 new ConfigView(protocolId, manifest, ctx) 传入。";
                SaveButton.IsEnabled = false;
                ResetButton.IsEnabled = false;
                return;
            }

            if (_ctx == null)
            {
                SubtitleText.Text = "缺少执行上下文，无法读写配置文件。";
                return;
            }

            if (_schemaIssues.Count > 0)
            {
                SubtitleText.Text = "schema 本身写错了（" + _schema.Source + "），下面每条都是字段级原因。";
                ShowIssues(_schemaIssues.Select(i => i.Describe()).ToList(), "schema 非法");
                SaveButton.IsEnabled = false;
                ResetButton.IsEnabled = false;
                return;
            }

            if (_schema == null)
            {
                SubtitleText.Text = "该协议没有声明 config.schema，没有可编辑的配置项。";
                SaveButton.IsEnabled = false;
                ResetButton.IsEnabled = false;
                return;
            }

            SubtitleText.Text = $"由 config.schema 生成 · {CountLeaf(_schema.Root)} 个字段 · 源 {_schema.Source}";
            SaveButton.IsEnabled = true;
            ResetButton.IsEnabled = true;
        }

        private void ShowIssues(List<string> issues, string title)
        {
            _lastErrors.Clear();
            _lastErrors.AddRange(issues);

            if (issues.Count == 0)
            {
                IssueCard.Visibility = Visibility.Collapsed;
                IssueList.ItemsSource = null;
                return;
            }

            IssueTitle.Text = title ?? "配置有问题";
            IssueList.ItemsSource = issues;
            IssueCard.Visibility = Visibility.Visible;
        }

        // ---------------------------------------------------------------- 字段生成

        private void BuildFields(JsonElement effective)
        {
            if (_schema == null || _schema.Root == null) return;

            if (_schemaIssues.Count > 0) return;   // schema 坏了就不生成控件，避免误导

            if (!_schema.Root.IsObject)
            {
                FieldHost.Children.Add(BuildNote("schema 根必须是 object（现在是 " +
                    ConfigFieldTypes.Name(_schema.Root.Type) + "），无法生成表单。"));
                return;
            }

            if (_schema.Root.Properties.Count == 0)
            {
                FieldHost.Children.Add(BuildNote("schema 没有声明任何 properties。"));
                return;
            }

            foreach (var field in _schema.Root.Properties)
            {
                var value = ChildValue(effective, field.Name);
                FieldHost.Children.Add(BuildField(field, value, _schema.Root));
            }
        }

        /// <summary>一个字段：对象 → 分组卡片；标量 → 一行"标签 + 控件"。</summary>
        private FrameworkElement BuildField(ConfigField field, JsonElement value, ConfigField parent)
        {
            if (field.Type == ConfigFieldType.Object && field.Properties.Count > 0)
                return BuildGroup(field, value);

            return BuildRow(field, value, parent);
        }

        private FrameworkElement BuildGroup(ConfigField field, JsonElement value)
        {
            var card = new Border
            {
                Style = Res<Style>("Control.Card"),
                Margin = Res<Thickness>("Space.Margin.Stack")
            };

            var stack = new StackPanel();

            var head = new TextBlock
            {
                Text = field.Label,
                Style = Res<Style>("Text.Base"),
                FontWeight = FontWeights.SemiBold
            };
            stack.Children.Add(head);

            if (!string.IsNullOrWhiteSpace(field.Description))
            {
                stack.Children.Add(new TextBlock
                {
                    Text = field.Description,
                    Style = Res<Style>("Text.Subtitle"),
                    TextWrapping = TextWrapping.Wrap,
                    Margin = Res<Thickness>("Space.Margin.XS")
                });
            }

            foreach (var child in field.Properties)
            {
                var childValue = value.ValueKind == JsonValueKind.Object
                    ? ChildValue(value, child.Name)
                    : default;
                stack.Children.Add(BuildField(child, childValue, field));
            }

            card.Child = stack;
            return card;
        }

        private FrameworkElement BuildRow(ConfigField field, JsonElement value, ConfigField parent)
        {
            var grid = new Grid { Margin = Res<Thickness>("Config.Row.Margin") };

            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = Res<GridLength>("Config.Label.Width") });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

            // ---- 左侧标签 ----
            var labelStack = new StackPanel { Margin = Res<Thickness>("Config.Label.Margin") };

            // 星级来自所在 object 的 required，而不是根：嵌套分组的必填要各自算
            var isRequired = parent != null &&
                             parent.Required.Contains(field.Name, StringComparer.Ordinal);

            labelStack.Children.Add(new TextBlock
            {
                Text = field.Label + (isRequired ? " *" : string.Empty),
                Style = Res<Style>("Text.Base"),
                TextWrapping = TextWrapping.Wrap
            });

            if (!string.IsNullOrWhiteSpace(field.Description))
            {
                // 描述只占一行：内容区在小窗口下只有约 250px，两行描述（34px）
                // 乘以字段数就是第二位小数的浪费，直接导致第二个字段被挤出可视区。
                // 完整描述放 ToolTip，需要时悬停/长按可看。
                labelStack.Children.Add(new TextBlock
                {
                    Text = field.Description,
                    Style = Res<Style>("Text.Subtitle"),
                    TextTrimming = TextTrimming.CharacterEllipsis,
                    TextWrapping = TextWrapping.NoWrap,
                    ToolTip = field.Description,
                    Margin = Res<Thickness>("Space.Margin.XS")
                });
            }

            Grid.SetColumn(labelStack, 0);
            grid.Children.Add(labelStack);

            // ---- 右侧控件 ----
            var editor = BuildEditor(field, value);
            if (editor != null)
            {
                Grid.SetColumn(editor, 1);
                grid.Children.Add(editor);
            }

            return grid;
        }

        private FrameworkElement BuildEditor(ConfigField field, JsonElement value)
        {
            if (field.Enum.Count > 0) return BuildCombo(field, value);
            if (field.Type == ConfigFieldType.Boolean) return BuildSwitch(field, value);
            if (field.IsNumeric) return field.HasRange ? BuildNumberWithSlider(field, value) : BuildNumber(field, value);
            if (field.Type == ConfigFieldType.Array) return BuildArrayBox(field, value);
            return BuildTextBox(field, value);
        }

        // ---- string ----

        private FrameworkElement BuildTextBox(ConfigField field, JsonElement value)
        {
            var box = new TextBox
            {
                Style = Res<Style>("Control.TextBox"),
                Text = value.ValueKind == JsonValueKind.String ? (value.GetString() ?? string.Empty) : string.Empty,
                ToolTip = string.IsNullOrWhiteSpace(field.Description) ? null : field.Description
            };
            EnsureHit(box);

            _getters[field] = () => box.Text ?? string.Empty;
            return box;
        }

        // ---- number / integer ----

        private FrameworkElement BuildNumber(ConfigField field, JsonElement value)
        {
            var box = new TextBox
            {
                Style = Res<Style>("Control.TextBox"),
                Text = NumberText(field, value),
                MinWidth = Res<GridLength>("Config.Number.Width").Value,
                ToolTip = RangeTip(field)
            };
            EnsureHit(box);

            _getters[field] = () => ParseNumber(field, box.Text, value);
            return box;
        }

        private FrameworkElement BuildNumberWithSlider(ConfigField field, JsonElement value)
        {
            var min = field.Minimum ?? 0d;
            var max = field.Maximum ?? 0d;
            if (max < min) max = min;                      // schema 自检已拦，这里只是保险
            if (Math.Abs(max - min) < double.Epsilon) max = min + 1;

            var grid = new Grid();
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = Res<GridLength>("Config.Number.Width") });

            var current = NumberValue(field, value);
            if (current < min) current = min;
            if (current > max) current = max;

            var slider = new Slider
            {
                Style = Res<Style>("Config.Slider"),
                Minimum = min,
                Maximum = max,
                Value = current,
                TickFrequency = field.Type == ConfigFieldType.Integer
                    ? 1d
                    : Math.Max((max - min) / 100d, 0.0001d),
                SmallChange = 1d,
                LargeChange = Math.Max((max - min) / 10d, 1d),
                ToolTip = RangeTip(field)
            };
            EnsureHit(slider);

            var box = new TextBox
            {
                Style = Res<Style>("Control.TextBox"),
                Text = NumberText(field, value),
                Margin = Res<Thickness>("Space.Margin.Inline"),
                ToolTip = RangeTip(field),
                // 显式给一个紧凑的 Padding：模板里 PART_ContentHost 的 Margin 绑定
                // 的是 Padding，默认 Space.Pad.M 四边都是 12，在 44 高的框里
                // 上下就吃掉 24px。实测这条不是文字不可见的唯一原因，但收紧后
                // 至少不会因为垂直空间不足而裁掉字形。
                Padding = new Thickness(8, 0, 8, 0),
                HorizontalContentAlignment = HorizontalAlignment.Left
            };
            EnsureHit(box);

            slider.ValueChanged += (s, e) =>
            {
                if (_syncing) return;
                _syncing = true;
                box.Text = NumberText(field, JsonSerializer.SerializeToElement(Coerce(field, slider.Value)));
                _syncing = false;
            };

            box.TextChanged += (s, e) =>
            {
                if (_syncing) return;
                if (!double.TryParse(box.Text, NumberStyles.Float, CultureInfo.InvariantCulture, out var v))
                    return;
                if (v < min || v > max) return;

                _syncing = true;
                slider.Value = v;
                _syncing = false;
            };

            Grid.SetColumn(slider, 0);
            grid.Children.Add(slider);

            Grid.SetColumn(box, 1);
            grid.Children.Add(box);

            _getters[field] = () => ParseNumber(field, box.Text, value);
            return grid;
        }

        // ---- boolean ----

        private FrameworkElement BuildSwitch(ConfigField field, JsonElement value)
        {
            var check = new CheckBox
            {
                Style = Res<Style>("Control.CheckBox.Switch"),
                IsChecked = value.ValueKind == JsonValueKind.True,
                HorizontalAlignment = HorizontalAlignment.Left,
                ToolTip = string.IsNullOrWhiteSpace(field.Description) ? null : field.Description
            };
            EnsureHit(check);

            _getters[field] = () => check.IsChecked == true;
            return check;
        }

        // ---- enum ----

        private FrameworkElement BuildCombo(ConfigField field, JsonElement value)
        {
            var items = field.Enum.Select(v => new EnumItem(Display(v), v)).ToList();

            var combo = new ComboBox
            {
                Style = Res<Style>("Config.ComboBox"),
                ItemsSource = items,
                ToolTip = string.IsNullOrWhiteSpace(field.Description) ? null : field.Description
            };
            EnsureHit(combo);

            var index = items.FindIndex(i => JsonEquals(i.Value, value));
            if (index < 0)
            {
                var def = field.Default;
                if (def.HasValue) index = items.FindIndex(i => JsonEquals(i.Value, def.Value));
            }
            combo.SelectedIndex = index >= 0 ? index : 0;

            _getters[field] = () =>
            {
                if (combo.SelectedItem is EnumItem item) return CloneValue(item.Value);
                return CloneValue(value);
            };

            return combo;
        }

        // ---- array ----

        private FrameworkElement BuildArrayBox(ConfigField field, JsonElement value)
        {
            var text = value.ValueKind == JsonValueKind.Array
                ? JsonSerializer.Serialize(CloneValue(value), Json.Options)
                : "[]";

            var box = new TextBox
            {
                Style = Res<Style>("Config.TextBox.Multiline"),
                Text = text,
                ToolTip = string.IsNullOrWhiteSpace(field.Description)
                    ? "以 JSON 数组文本编辑"
                    : field.Description
            };
            EnsureHit(box);

            _getters[field] = () =>
            {
                try
                {
                    using var doc = JsonDocument.Parse(string.IsNullOrWhiteSpace(box.Text) ? "[]" : box.Text);
                    return CloneValue(doc.RootElement);
                }
                catch
                {
                    return CloneValue(value);   // 解析失败就保留原值，不把配置写坏
                }
            };

            return box;
        }

        private FrameworkElement BuildNote(string text)
        {
            return new TextBlock
            {
                Text = text,
                Style = Res<Style>("Text.Dim"),
                TextWrapping = TextWrapping.Wrap,
                Margin = Res<Thickness>("Space.Margin.Stack")
            };
        }

        // ---------------------------------------------------------------- 保存取值

        private JsonElement BuildPayload()
        {
            var node = _schema.Root.IsObject ? CollectObject(_schema.Root) : Collect(_schema.Root);

            // schema 之外的键不能因为一次保存被吞掉：用户可能手写过自定义项
            if (node is Dictionary<string, object> dict)
            {
                JsonElement old = default;
                try { old = _ctx.Config.GetRaw(_protocolId); } catch { }
                PreserveExtras(dict, _schema.Root, old);
            }

            return JsonSerializer.SerializeToElement(node ?? new Dictionary<string, object>());
        }

        private Dictionary<string, object> CollectObject(ConfigField field)
        {
            var dict = new Dictionary<string, object>(StringComparer.Ordinal);
            foreach (var child in field.Properties)
            {
                var v = Collect(child);
                if (v != null) dict[child.Name] = v;
            }
            return dict;
        }

        private object Collect(ConfigField field)
        {
            if (field.Type == ConfigFieldType.Object && field.Properties.Count > 0)
                return CollectObject(field);

            if (_getters.TryGetValue(field, out var get)) return get();
            return null;
        }

        private static void PreserveExtras(Dictionary<string, object> target, ConfigField field, JsonElement old)
        {
            if (target == null || old.ValueKind != JsonValueKind.Object) return;

            foreach (var prop in old.EnumerateObject())
            {
                if (target.TryGetValue(prop.Name, out var existing))
                {
                    var child = field?.Find(prop.Name);
                    if (child != null && existing is Dictionary<string, object> sub && prop.Value.ValueKind == JsonValueKind.Object)
                        PreserveExtras(sub, child, prop.Value);
                    continue;
                }

                target[prop.Name] = CloneValue(prop.Value);
            }
        }

        // ---------------------------------------------------------------- 小工具

        private static JsonElement ChildValue(JsonElement parent, string name)
        {
            if (parent.ValueKind == JsonValueKind.Object && parent.TryGetProperty(name, out var v))
                return v;
            return default;
        }

        private static double NumberValue(ConfigField field, JsonElement value)
        {
            switch (value.ValueKind)
            {
                case JsonValueKind.Number: return value.GetDouble();
                case JsonValueKind.String:
                    return double.TryParse(value.GetString(), NumberStyles.Float,
                                           CultureInfo.InvariantCulture, out var d) ? d : 0d;
                default: return 0d;
            }
        }

        private static string NumberText(ConfigField field, JsonElement value)
        {
            switch (value.ValueKind)
            {
                case JsonValueKind.Number: return value.GetRawText();
                case JsonValueKind.String: return value.GetString() ?? string.Empty;
                default: return field.Type == ConfigFieldType.Integer ? "0" : "0";
            }
        }

        /// <summary>数字框取值：解析不出来就退回原值，不能把 null 写进配置。</summary>
        private static object ParseNumber(ConfigField field, string text, JsonElement fallback)
        {
            if (field.Type == ConfigFieldType.Integer)
            {
                if (long.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var l))
                    return l;
                if (double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var d))
                    return (long)Math.Round(d);
            }
            else
            {
                if (double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var d))
                    return d;
            }

            return fallback.ValueKind == JsonValueKind.Number
                ? CloneValue(fallback)
                : (field.Type == ConfigFieldType.Integer ? (object)0L : 0d);
        }

        private static object Coerce(ConfigField field, double v) =>
            field.Type == ConfigFieldType.Integer ? (object)(long)Math.Round(v) : v;

        private static string RangeTip(ConfigField field)
        {
            if (!field.HasRange) return field.Description;

            var min = field.Minimum.Value.ToString("0.###", CultureInfo.InvariantCulture);
            var max = field.Maximum.Value.ToString("0.###", CultureInfo.InvariantCulture);
            return $"取值范围 {min} .. {max}" +
                   (string.IsNullOrWhiteSpace(field.Description) ? string.Empty : " · " + field.Description);
        }

        private static string Display(JsonElement e)
        {
            switch (e.ValueKind)
            {
                case JsonValueKind.String: return e.GetString() ?? string.Empty;
                case JsonValueKind.Number: return e.GetRawText();
                case JsonValueKind.True: return "是";
                case JsonValueKind.False: return "否";
                default: return e.GetRawText();
            }
        }

        private static bool JsonEquals(JsonElement a, JsonElement b)
        {
            if (a.ValueKind == JsonValueKind.Undefined || b.ValueKind == JsonValueKind.Undefined)
                return false;
            if (a.ValueKind != b.ValueKind) return false;

            switch (a.ValueKind)
            {
                case JsonValueKind.String:
                    return string.Equals(a.GetString(), b.GetString(), StringComparison.Ordinal);
                case JsonValueKind.Number:
                    return Math.Abs(a.GetDouble() - b.GetDouble()) < double.Epsilon;
                case JsonValueKind.True:
                case JsonValueKind.False:
                    return true;
                default:
                    return string.Equals(a.GetRawText(), b.GetRawText(), StringComparison.Ordinal);
            }
        }

        /// <summary>JsonElement → CLR 值，用于序列化回配置。</summary>
        private static object CloneValue(JsonElement e)
        {
            switch (e.ValueKind)
            {
                case JsonValueKind.String: return e.GetString();
                case JsonValueKind.Number:
                    if (e.TryGetInt64(out var l)) return l;
                    return e.GetDouble();
                case JsonValueKind.True: return true;
                case JsonValueKind.False: return false;
                case JsonValueKind.Array:
                {
                    var list = new List<object>();
                    foreach (var item in e.EnumerateArray()) list.Add(CloneValue(item));
                    return list;
                }
                case JsonValueKind.Object:
                {
                    var dict = new Dictionary<string, object>(StringComparer.Ordinal);
                    foreach (var p in e.EnumerateObject()) dict[p.Name] = CloneValue(p.Value);
                    return dict;
                }
                default: return null;
            }
        }

        private static int CountLeaf(ConfigField field)
        {
            if (field == null) return 0;
            if (field.Properties.Count == 0) return 1;
            return field.Properties.Sum(CountLeaf);
        }

        /// <summary>
        /// 把热区拉到令牌值。模板本身已经写了 Size.Hit，但控件被父容器压缩时
        /// 只有 MinHeight/MinWidth 能兜住 —— check-touch-size 量的是最终尺寸。
        /// </summary>
        private void EnsureHit(FrameworkElement element)
        {
            if (element == null) return;

            var hit = Res<double>("Size.Hit");
            if (hit <= 0) hit = 44d;   // 令牌字典没合进来时才用兜底值

            element.MinHeight = Math.Max(element.MinHeight, hit);
            element.MinWidth = Math.Max(element.MinWidth, hit);
        }

        private T Res<T>(string key)
        {
            var value = TryFindResource(key);
            return value is T typed ? typed : default;
        }

        private void OnSaveClick(object sender, RoutedEventArgs e) => Save();

        private void OnResetClick(object sender, RoutedEventArgs e) => ResetToDefaults();

        /// <summary>下拉项：显示文本与原始 JSON 值分离，保存时不丢类型。</summary>
        private sealed class EnumItem
        {
            public EnumItem(string text, JsonElement value)
            {
                Text = text;
                Value = value;
            }

            public string Text { get; }
            public JsonElement Value { get; }

            public override string ToString() => Text;
        }
    }
}

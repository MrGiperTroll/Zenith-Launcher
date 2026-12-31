using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;

namespace ZenithLauncher.Plugins.BackgroundParticles;

internal sealed class ParticleSettingsView : StackPanel
{
    private readonly ParticleSettings _settings;
    private readonly Func<string> _getLanguage;
    private readonly Action _onChanged;
    private readonly Action _onClearSnow;

    private readonly Dictionary<string, Button> _modeButtons = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, Button> _paletteButtons = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, Button> _weatherButtons = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<Control> _particleOnlyRows = new();
    private readonly List<Control> _leavesOnlyRows = new();
    private readonly List<Control> _customOnlyRows = new();
    private readonly List<Control> _snowOnlyRows = new();
    private readonly List<Control> _weatherSupportRows = new();
    private readonly List<Control> _physicsDependentControls = new();

    private TextBlock? _customImageLabel;
    private Button? _clearCustomImageBtn;

    public ParticleSettingsView(
        ParticleSettings settings,
        Func<string> getLanguage,
        Action onChanged,
        Action onClearSnow)
    {
        _settings = settings;
        _getLanguage = getLanguage;
        _onChanged = onChanged;
        _onClearSnow = onClearSnow;
        Spacing = 12;
        BuildUi();
        SyncVisibilityAndStates();
    }

    public void RefreshLanguage(string _)
    {
        Children.Clear();
        _modeButtons.Clear();
        _paletteButtons.Clear();
        _weatherButtons.Clear();
        _particleOnlyRows.Clear();
        _leavesOnlyRows.Clear();
        _customOnlyRows.Clear();
        _snowOnlyRows.Clear();
        _weatherSupportRows.Clear();
        _physicsDependentControls.Clear();
        BuildUi();
        SyncVisibilityAndStates();
    }

    private void BuildUi()
    {
        var lang = NormalizeLang(_getLanguage());

        var modesPanel = new WrapPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
        foreach (var (id, label) in new[]
        {
            ("Off", Tr(lang, "Off", "Выкл", "Aus", "Désactivé", "Kapalı", "Вимк")),
            ("Snow", Tr(lang, "Snow", "Снег", "Schnee", "Neige", "Kar", "Сніг")),
            ("Leaves", Tr(lang, "Leaves", "Листья", "Laub", "Feuilles", "Yaprak", "Листя")),
            ("Sakura", Tr(lang, "Sakura", "Сакура", "Sakura", "Sakura", "Sakura", "Сакура")),
            ("Custom", Tr(lang, "Custom", "Своё", "Eigenes", "Perso", "Özel", "Своє"))
        })
        {
            var btn = CreatePillButton(label, () =>
            {
                _settings.ParticleType = id;
                Commit();
            });
            _modeButtons[id] = btn;
            modesPanel.Children.Add(btn);
        }
        Children.Add(CreateRow(
            Tr(lang, "Effect", "Эффект", "Effekt", "Effet", "Efekt", "Ефект"),
            Tr(lang, "Choose an ambient particle effect or turn it off.", "Выберите эффект частиц или выключите его.", "Partikeleffekt wählen oder ausschalten.", "Choisir un effet de particules ou le désactiver.", "Parçacık efektini seçin veya kapatın.", "Виберіть ефект частинок або вимкніть його."),
            modesPanel));

        var palettePanel = new WrapPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
        foreach (var (id, label) in new[]
        {
            ("Spring", Tr(lang, "Spring", "Весна", "Frühling", "Printemps", "İlkbahar", "Весна")),
            ("Golden", Tr(lang, "Golden", "Золото", "Gold", "Or", "Altın", "Золото")),
            ("Autumn", Tr(lang, "Autumn", "Осень", "Herbst", "Automne", "Sonbahar", "Осінь")),
            ("Forest", Tr(lang, "Forest", "Лес", "Wald", "Forêt", "Orman", "Ліс"))
        })
        {
            var btn = CreatePillButton(label, () =>
            {
                _settings.LeafPalette = id;
                Commit();
            });
            _paletteButtons[id] = btn;
            palettePanel.Children.Add(btn);
        }
        AddSection(_leavesOnlyRows, CreateRow(
            Tr(lang, "Leaf Palette", "Палитра листьев", "Laubpalette", "Palette de feuilles", "Yaprak Paleti", "Палітра листя"),
            Tr(lang, "Color tint applied to falling leaves.", "Цветовая гамма падающих листьев.", "Farbton der fallenden Blätter.", "Teinte appliquée aux feuilles.", "Düşen yaprakların renk tonu.", "Колірна гама опалого листя."),
            palettePanel));

        _customImageLabel = new TextBlock
        {
            FontSize = 12,
            MaxWidth = 170,
            TextTrimming = TextTrimming.CharacterEllipsis,
            VerticalAlignment = VerticalAlignment.Center
        };
        _customImageLabel.Bind(TextBlock.ForegroundProperty, this.GetResourceObservable("TextSecondaryBrush"));

        var labelBox = new Border
        {
            CornerRadius = new CornerRadius(6),
            BorderThickness = new Thickness(1),
            Height = 30,
            Padding = new Thickness(10, 0),
            Child = _customImageLabel
        };
        labelBox.Bind(Border.BackgroundProperty, this.GetResourceObservable("FieldBrush"));
        labelBox.Bind(Border.BorderBrushProperty, this.GetResourceObservable("BorderDarkBrush"));

        var browseBtn = new Button
        {
            Content = Tr(lang, "Browse", "Выбрать", "Wählen", "Parcourir", "Seç", "Вибрати"),
            Height = 30,
            Padding = new Thickness(12, 0),
            VerticalAlignment = VerticalAlignment.Center
        };
        browseBtn.Classes.Add("subBtn");
        browseBtn.Click += async (_, _) => await PickCustomImageAsync(lang);

        _clearCustomImageBtn = new Button
        {
            Content = "×",
            Width = 30,
            Height = 30,
            Padding = new Thickness(0),
            VerticalAlignment = VerticalAlignment.Center
        };
        _clearCustomImageBtn.Classes.Add("subBtn");
        _clearCustomImageBtn.Click += (_, _) =>
        {
            _settings.CustomImagePath = string.Empty;
            Commit();
        };

        var customControls = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 6,
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Center,
            Children = { labelBox, browseBtn, _clearCustomImageBtn }
        };
        AddSection(_customOnlyRows, CreateRow(
            Tr(lang, "Custom Image", "Своё изображение", "Eigenes Bild", "Image personnalisée", "Özel Görsel", "Власне зображення"),
            Tr(lang, "PNG, WebP, or JPG sprite for falling particles.", "PNG, WebP или JPG для падающих частиц.", "PNG, WebP oder JPG für Partikel.", "PNG, WebP ou JPG pour les particules.", "Parçacıklar için PNG, WebP veya JPG.", "PNG, WebP або JPG для частинок."),
            customControls));

        AddSection(_snowOnlyRows, CreateToggleRow(
            Tr(lang, "Hover Pop", "Лопание снежинок", "Schneeflocken-Pop", "Éclater au survol", "Üzerinde Patlat", "Лускання сніжинок"),
            Tr(lang, "Pop snowflakes into pixel shards near the cursor.", "Снежинки рассыпаются у курсора.", "Flocken zerplatzen beim Mauszeiger.", "Les flocons éclatent près du curseur.", "Kar taneleri imleçte patlar.", "Сніжинки розсипаються біля курсора."),
            _settings.SnowHoverPopEnabled,
            v => { _settings.SnowHoverPopEnabled = v; Commit(); }));

        AddSection(_snowOnlyRows, CreateToggleRow(
            Tr(lang, "Cursor Wake", "След курсора", "Mausspur", "Sillage du curseur", "İmleç İzi", "Слід курсора"),
            Tr(lang, "Push nearby snowflakes aside when moving the mouse.", "Расталкивать снежинки движением мыши.", "Flocken mit der Maus wegdrücken.", "Écarter les flocons avec la souris.", "Fare hareketiyle karı dağıt.", "Розштовхувати сніжинки курсором."),
            _settings.SnowCursorWakeEnabled,
            v => { _settings.SnowCursorWakeEnabled = v; Commit(); }));

        AddSection(_weatherSupportRows, CreateToggleRow(
            Tr(lang, "Drift Physics", "Физика сугробов", "Drift-Physik", "Physique d'accumulation", "Birikme Fiziği", "Фізика заметів"),
            Tr(lang, "Settle particles onto UI cards with cursor brushing.", "Оседание частиц на карточках интерфейса.", "Partikel sammeln sich auf Karten.", "Dépôt des particules sur les cartes.", "Parçacıklar kartların üzerinde birikir.", "Осідання частинок на картках інтерфейсу."),
            _settings.SnowPhysicsEnabled,
            v => { _settings.SnowPhysicsEnabled = v; Commit(); }));

        var weatherModePanel = new WrapPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
        foreach (var (id, label, getter, setter) in new (string, string, Func<bool>, Action<bool>)[]
        {
            ("Snow", Tr(lang, "Snow", "Снег", "Schnee", "Neige", "Kar", "Сніг"), () => _settings.WeatherSnowEnabled, v => _settings.WeatherSnowEnabled = v),
            ("Leaves", Tr(lang, "Leaves", "Листья", "Laub", "Feuilles", "Yaprak", "Листя"), () => _settings.WeatherLeavesEnabled, v => _settings.WeatherLeavesEnabled = v),
            ("Sakura", Tr(lang, "Sakura", "Сакура", "Sakura", "Sakura", "Sakura", "Сакура"), () => _settings.WeatherSakuraEnabled, v => _settings.WeatherSakuraEnabled = v)
        })
        {
            var btn = CreatePillButton(label, () =>
            {
                setter(!getter());
                Commit();
            });
            _weatherButtons[id] = btn;
            _physicsDependentControls.Add(btn);
            weatherModePanel.Children.Add(btn);
        }
        AddSection(_weatherSupportRows, CreateRow(
            Tr(lang, "Physics Modes", "Режимы физики", "Physik-Modi", "Modes physiques", "Fizik Modları", "Режими фізики"),
            Tr(lang, "Choose which particle effects accumulate.", "Выберите, какие эффекты оседают.", "Wählen, welche Effekte sich sammeln.", "Choisir les effets qui s'accumulent.", "Hangi efektlerin birikeceğini seçin.", "Виберіть, які ефекти осідають."),
            weatherModePanel));

        AddPhysicsToggle(
            Tr(lang, "Even settling", "Равномерное оседание", "Gleichmäßige Verteilung", "Répartition uniforme", "Dengeli birikim", "Рівномірне осідання"),
            Tr(lang, "Particles fall in front of and behind cards, settling at different levels.", "Частицы летят перед элементами и за ними, оседая на разных уровнях.", "Partikel fallen vor und hinter Karten und sammeln sich auf verschiedenen Ebenen.", "Les particules passent devant et derrière les cartes et se déposent à différents niveaux.", "Parçacıklar kartların önünden ve arkasından düşer, farklı seviyelerde birikir.", "Частинки летять перед елементами й за ними, осідаючи на різних рівнях."),
            _settings.SnowEvenSettlingEnabled,
            v => { _settings.SnowEvenSettlingEnabled = v; Commit(); }, "EvenSnowSettling");

        AddPhysicsToggle(
            Tr(lang, "Bottom Edge Accumulation", "Накопление у нижнего края", "Unten ansammeln", "Accumulation en bas", "Alt Kenarda Birikme", "Накопичення біля нижнього краю"),
            Tr(lang, "Allow drifts along the bottom of the window.", "Сугробы у нижней границы окна.", "Schneewehen am unteren Rand.", "Accumulation en bas de la fenêtre.", "Pencere alt kenarında birikim.", "Замети біля нижньої межі вікна."),
            _settings.SnowBottomAccumulationEnabled,
            v => { _settings.SnowBottomAccumulationEnabled = v; Commit(); });

        AddPhysicsToggle(
            Tr(lang, "Cursor Clearing", "Сметание курсором", "Mit Maus fegen", "Balayage au curseur", "İmleçle Temizleme", "Змітання курсором"),
            Tr(lang, "Brush accumulated drifts away with the cursor.", "Счищать осевшие сугробы курсором.", "Schneewehen mit der Maus wegwischen.", "Balayer l'accumulation avec la souris.", "Birikimi imleçle temizle.", "Зчищати замети курсором."),
            _settings.SnowCursorInteractionEnabled,
            v => { _settings.SnowCursorInteractionEnabled = v; Commit(); });

        AddPhysicsToggle(
            Tr(lang, "Persist Across Restarts", "Сохранять между запусками", "Speichern", "Conserver", "Kaydet", "Зберігати між запусками"),
            Tr(lang, "Restore drifts after reopening the launcher.", "Восстанавливать сугробы после перезапуска.", "Driftstand nach Neustart wiederherstellen.", "Restaurer l'accumulation au redémarrage.", "Yeniden başlatınca birikimi koru.", "Відновлювати замети після перезапуску."),
            _settings.SnowPersistenceEnabled,
            v => { _settings.SnowPersistenceEnabled = v; Commit(); });

        AddPhysicsSlider(
            Tr(lang, "Accumulation Speed", "Скорость накопления", "Ansammelrate", "Vitesse d'accumulation", "Birikme Hızı", "Швидкість накопичення"),
            Tr(lang, "How quickly drifts build up on cards.", "Как быстро растут сугробы.", "Wie schnell sich Schnee sammelt.", "Vitesse de dépôt sur les cartes.", "Birikme hızı.", "Як швидко ростуть замети."),
            0.3, 3.0, 0.05, _settings.SnowAccumulationRate,
            v => v.ToString("0.0x", CultureInfo.InvariantCulture),
            v => { _settings.SnowAccumulationRate = v; Commit(); });

        AddPhysicsSlider(
            Tr(lang, "Max Drift Height", "Макс. высота сугробов", "Max. Höhe", "Hauteur max.", "Maks. Yükseklik", "Макс. висота заметів"),
            Tr(lang, "Organic upper bound for drift depth.", "Верхний предел толщины слоя.", "Obergrenze der Schneehöhe.", "Limite supérieure de hauteur.", "Üst birikme sınırı.", "Верхня межа висоти заметів."),
            6.0, 48.0, 1.0, _settings.SnowMaxHeight,
            v => $"{Math.Round(v):0} px",
            v => { _settings.SnowMaxHeight = v; Commit(); });

        var clearBtn = new Button
        {
            Content = Tr(lang, "Clear Snow", "Очистить снег", "Schnee leeren", "Effacer la neige", "Karı Temizle", "Очистити сніг"),
            Height = 30,
            Padding = new Thickness(12, 0),
            HorizontalAlignment = HorizontalAlignment.Right
        };
        clearBtn.Classes.Add("subBtn");
        clearBtn.Click += (_, _) => _onClearSnow();
        AddSection(_weatherSupportRows, CreateRow(
            Tr(lang, "Clear Drifts", "Сбросить накопления", "Drift zurücksetzen", "Réinitialiser", "Birikimi Sıfırla", "Скинути накопичення"),
            Tr(lang, "Remove all settled drifts from disk and screen.", "Убрать все сугробы с экрана и диска.", "Alle Ablagerungen entfernen.", "Supprimer tous les dépôts.", "Tüm birikimi sil.", "Прибрати всі замети."),
            clearBtn));

        AddSection(_particleOnlyRows, CreateSliderRow(
            Tr(lang, "Density", "Плотность", "Dichte", "Densité", "Yoğunluk", "Щільність"),
            Tr(lang, "Number of simultaneous falling particles.", "Количество частиц на экране.", "Anzahl gleichzeitiger Partikel.", "Nombre de particules à l'écran.", "Ekrandaki parçacık sayısı.", "Кількість частинок на екрані."),
            10, 160, 1, _settings.Count,
            v => Math.Round(v).ToString("0", CultureInfo.InvariantCulture),
            v => { _settings.Count = (int)Math.Round(v); Commit(); }));

        AddSection(_particleOnlyRows, CreateSliderRow(
            Tr(lang, "Speed", "Скорость", "Geschwindigkeit", "Vitesse", "Hız", "Швидкість"),
            Tr(lang, "Fall speed multiplier.", "Множитель скорости падения.", "Fallgeschwindigkeitsfaktor.", "Multiplicateur de vitesse.", "Düşme hızı çarpanı.", "Множник швидкості падіння."),
            0.2, 2.5, 0.05, _settings.Speed,
            v => v.ToString("0.0x", CultureInfo.InvariantCulture),
            v => { _settings.Speed = v; Commit(); }));

        AddSection(_particleOnlyRows, CreateSliderRow(
            Tr(lang, "Wind", "Ветер", "Wind", "Vent", "Rüzgar", "Вітер"),
            Tr(lang, "Horizontal drift and sway.", "Горизонтальный снос частиц.", "Seitlicher Drift.", "Dérive horizontale.", "Yatay savrulma.", "Горизонтальний знос."),
            -1.5, 1.5, 0.05, _settings.Wind,
            v => (v >= 0 ? "+" : "") + v.ToString("0.0", CultureInfo.InvariantCulture),
            v => { _settings.Wind = v; Commit(); }));

        AddSection(_particleOnlyRows, CreateSliderRow(
            Tr(lang, "Size", "Размер", "Größe", "Taille", "Boyut", "Розмір"),
            Tr(lang, "Sprite scale multiplier.", "Масштаб спрайтов частиц.", "Partikelgröße.", "Échelle des particules.", "Parçacık ölçeği.", "Масштаб частинок."),
            0.4, 2.2, 0.05, _settings.Size,
            v => v.ToString("0.0x", CultureInfo.InvariantCulture),
            v => { _settings.Size = v; Commit(); }));

        AddSection(_particleOnlyRows, CreateSliderRow(
            Tr(lang, "Opacity", "Прозрачность", "Deckkraft", "Opacité", "Opaklık", "Прозорість"),
            Tr(lang, "Overall particle transparency.", "Общая видимость частиц.", "Sichtbarkeit der Partikel.", "Transparence globale.", "Genel görünürlük.", "Загальна прозорість."),
            0.15, 1.0, 0.02, _settings.Opacity,
            v => $"{Math.Round(v * 100):0}%",
            v => { _settings.Opacity = v; Commit(); }));
    }

    private void Commit()
    {
        SyncVisibilityAndStates();
        _onChanged();
    }

    private void SyncVisibilityAndStates()
    {
        var type = _settings.ParticleType ?? "Off";
        var enabled = !string.Equals(type, "Off", StringComparison.OrdinalIgnoreCase);
        var isSnow = string.Equals(type, "Snow", StringComparison.OrdinalIgnoreCase);
        var isLeaves = string.Equals(type, "Leaves", StringComparison.OrdinalIgnoreCase);
        var isSakura = string.Equals(type, "Sakura", StringComparison.OrdinalIgnoreCase);
        var isCustom = string.Equals(type, "Custom", StringComparison.OrdinalIgnoreCase);

        foreach (var kv in _modeButtons)
            kv.Value.Classes.Set("active", string.Equals(kv.Key, type, StringComparison.OrdinalIgnoreCase));
        foreach (var kv in _paletteButtons)
            kv.Value.Classes.Set("active", string.Equals(kv.Key, _settings.LeafPalette, StringComparison.OrdinalIgnoreCase));

        SetActive(_weatherButtons, "Snow", _settings.WeatherSnowEnabled);
        SetActive(_weatherButtons, "Leaves", _settings.WeatherLeavesEnabled);
        SetActive(_weatherButtons, "Sakura", _settings.WeatherSakuraEnabled);

        foreach (var c in _particleOnlyRows) c.IsVisible = enabled;
        foreach (var c in _leavesOnlyRows) c.IsVisible = isLeaves;
        foreach (var c in _customOnlyRows) c.IsVisible = isCustom;
        foreach (var c in _snowOnlyRows) c.IsVisible = isSnow;
        foreach (var c in _weatherSupportRows) c.IsVisible = isSnow || isLeaves || isSakura;
        foreach (var c in _physicsDependentControls) c.IsEnabled = _settings.SnowPhysicsEnabled;

        if (_customImageLabel != null)
        {
            var lang = NormalizeLang(_getLanguage());
            _customImageLabel.Text = string.IsNullOrWhiteSpace(_settings.CustomImagePath)
                ? Tr(lang, "None selected", "Не выбрано", "Keines gewählt", "Aucune image", "Seçilmedi", "Не вибрано")
                : Path.GetFileName(_settings.CustomImagePath);
        }
        if (_clearCustomImageBtn != null)
            _clearCustomImageBtn.IsVisible = !string.IsNullOrWhiteSpace(_settings.CustomImagePath);
    }

    private static void SetActive(Dictionary<string, Button> map, string key, bool active)
    {
        if (map.TryGetValue(key, out var btn))
            btn.Classes.Set("active", active);
    }

    private void AddSection(List<Control> group, Control row)
    {
        var sep = CreateDivider();
        group.Add(sep);
        group.Add(row);
        Children.Add(sep);
        Children.Add(row);
    }

    private void AddPhysicsToggle(string title, string desc, bool value, Action<bool> onChange, string? controlName = null)
    {
        var row = CreateToggleRow(title, desc, value, onChange, out var sw);
        if (controlName != null) sw.Name = controlName;
        _physicsDependentControls.Add(sw);
        AddSection(_weatherSupportRows, row);
    }

    private void AddPhysicsSlider(string title, string desc, double min, double max, double step, double value, Func<double, string> fmt, Action<double> onChange)
    {
        var row = CreateSliderRow(title, desc, min, max, step, value, fmt, onChange, out var slider);
        _physicsDependentControls.Add(slider);
        AddSection(_weatherSupportRows, row);
    }

    private Control CreateDivider()
    {
        var div = new Border { Height = 1 };
        div.Bind(Border.BackgroundProperty, this.GetResourceObservable("BorderDarkBrush"));
        return div;
    }

    private Button CreatePillButton(string text, Action onClick)
    {
        var btn = new Button
        {
            Content = text,
            Margin = new Thickness(0, 0, 6, 4)
        };
        btn.Classes.Add("pillSelectBtn");
        btn.Click += (_, _) => onClick();
        return btn;
    }

    private Control CreateRow(string title, string desc, Control right)
    {
        var titleBlock = new TextBlock { Text = title };
        titleBlock.Classes.Add("itemTitle");
        var descBlock = new TextBlock { Text = desc, TextWrapping = TextWrapping.Wrap };
        descBlock.Classes.Add("itemDesc");

        var left = new StackPanel
        {
            Spacing = 2,
            VerticalAlignment = VerticalAlignment.Center,
            Children = { titleBlock, descBlock }
        };

        var grid = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("*,Auto"),
            ColumnSpacing = 14,
            VerticalAlignment = VerticalAlignment.Center
        };
        Grid.SetColumn(left, 0);
        Grid.SetColumn(right, 1);
        grid.Children.Add(left);
        grid.Children.Add(right);
        return grid;
    }

    private Control CreateToggleRow(string title, string desc, bool value, Action<bool> onChange) =>
        CreateToggleRow(title, desc, value, onChange, out _);

    private Control CreateToggleRow(string title, string desc, bool value, Action<bool> onChange, out ToggleSwitch toggle)
    {
        var sw = new ToggleSwitch
        {
            IsChecked = value,
            OnContent = null,
            OffContent = null,
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Center
        };
        Avalonia.Automation.AutomationProperties.SetName(sw, title);
        sw.IsCheckedChanged += (_, _) => onChange(sw.IsChecked == true);
        toggle = sw;
        return CreateRow(title, desc, sw);
    }

    private Control CreateSliderRow(string title, string desc, double min, double max, double step, double value, Func<double, string> fmt, Action<double> onChange) =>
        CreateSliderRow(title, desc, min, max, step, value, fmt, onChange, out _);

    private Control CreateSliderRow(string title, string desc, double min, double max, double step, double value, Func<double, string> fmt, Action<double> onChange, out Slider slider)
    {
        var badgeText = new TextBlock
        {
            Text = fmt(value),
            FontSize = 11.5,
            FontWeight = FontWeight.Bold,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center
        };
        badgeText.Bind(TextBlock.ForegroundProperty, this.GetResourceObservable("AccentBrush"));

        var badge = new Border
        {
            CornerRadius = new CornerRadius(6),
            BorderThickness = new Thickness(1),
            Height = 28,
            Width = 58,
            Padding = new Thickness(6, 0),
            VerticalAlignment = VerticalAlignment.Center,
            Child = badgeText
        };
        badge.Bind(Border.BackgroundProperty, this.GetResourceObservable("FieldBrush"));
        badge.Bind(Border.BorderBrushProperty, this.GetResourceObservable("BorderDarkBrush"));

        var s = new Slider
        {
            Width = 150,
            Minimum = min,
            Maximum = max,
            SmallChange = step,
            LargeChange = step * 4,
            Value = value,
            VerticalAlignment = VerticalAlignment.Center
        };
        s.PropertyChanged += (_, e) =>
        {
            if (e.Property == Slider.ValueProperty)
            {
                badgeText.Text = fmt(s.Value);
                onChange(s.Value);
            }
        };
        slider = s;

        var right = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 10,
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Center,
            Children = { s, badge }
        };
        return CreateRow(title, desc, right);
    }

    private async Task PickCustomImageAsync(string lang)
    {
        var topLevel = TopLevel.GetTopLevel(this);
        if (topLevel?.StorageProvider == null) return;

        var files = await topLevel.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = Tr(lang, "Select Particle Image", "Выберите изображение частиц", "Partikelbild wählen", "Sélectionner une image", "Parçacık Görseli Seç", "Виберіть зображення частинок"),
            AllowMultiple = false,
            FileTypeFilter =
            [
                new FilePickerFileType("Image Files (*.png, *.webp, *.jpg)") { Patterns = ["*.png", "*.webp", "*.jpg", "*.jpeg"] },
                FilePickerFileTypes.All
            ]
        });

        if (files.Count > 0)
        {
            _settings.CustomImagePath = files[0].Path.LocalPath;
            _settings.ParticleType = "Custom";
            Commit();
        }
    }

    private static string NormalizeLang(string? code)
    {
        var c = (code ?? "en").Trim().ToLowerInvariant();
        if (c.StartsWith("ru")) return "ru";
        if (c.StartsWith("de")) return "de";
        if (c.StartsWith("fr")) return "fr";
        if (c.StartsWith("tr")) return "tr";
        if (c.StartsWith("uk")) return "uk";
        return "en";
    }

    private static string Tr(string lang, string en, string ru, string de, string fr, string tr, string uk) => lang switch
    {
        "ru" => ru,
        "de" => de,
        "fr" => fr,
        "tr" => tr,
        "uk" => uk,
        _ => en
    };
}

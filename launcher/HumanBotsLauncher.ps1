<#
.SYNOPSIS
    Windows GUI launcher for CS2 HumanBots (offline, VAC-isolated). MIT licensed.
.DESCRIPTION
    Front end for installer\launch_offline.ps1 and installer\install_sandbox.ps1.
    All launch safety guards stay in launch_offline.ps1; the status bar here is informational.
.PARAMETER SelfTest
    Loads the XAML, checks controls and translations, runs the read-only safety check and exits.
#>
[CmdletBinding()]
param([switch]$SelfTest)

$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName PresentationFramework, PresentationCore, WindowsBase, System.Windows.Forms

$repoRoot      = Split-Path -Parent $PSScriptRoot
$launchScript  = Join-Path $repoRoot 'installer\launch_offline.ps1'
$installScript = Join-Path $repoRoot 'installer\install_sandbox.ps1'
$configFile    = Join-Path $env:LOCALAPPDATA 'cs2-human-bots\sandbox.json'
$powershellExe = Join-Path $env:SystemRoot 'System32\WindowsPowerShell\v1.0\powershell.exe'

$ranks = [ordered]@{
    p5k = 'Premier 5k'; p10k = 'Premier 10k'; p15k = 'Premier 15k'; p20k = 'Premier 20k'; p25k = 'Premier 25k+'
    c_s2 = 'Silver II'; c_se = 'Silver Elite'; c_gn2 = 'Gold Nova II'; c_mg1 = 'Master Guardian I'
    c_dmg = 'DMG'; c_lem = 'LEM'; c_ge = 'Global Elite'; pro = 'Tier-1 Pro'
}
$activeDuty = @('de_dust2', 'de_mirage', 'de_inferno', 'de_nuke', 'de_ancient', 'de_anubis', 'de_overpass', 'de_train', 'de_vertigo')
# Card name suffix -> launch_offline.ps1 -Preset ('' = Match My Rank)
$presets = [ordered]@{ Match = ''; Friend = 'friendgroup'; Silver = 'silver'; Balanced = 'balanced'; Faceit = 'faceit10'; Pro = 'pro'; Solo = 'soloq' }

# ---------------------------------------------------------------- translations
$lang = @{}
$lang['en'] = @{
    title = 'CS2 HumanBots Launcher'; recheck = 'Re-check Safety'; tabSimple = 'Simple'; tabAdvanced = 'Advanced'
    map = 'Map'; presetHeader = 'Choose a lobby'
    pMatch = 'Match My Rank'; dMatch = 'All bots play at the rank you pick.'
    pFriend = 'Friend Group 5-Stack'; dFriend = 'Mixed 5k to 25k on both teams.'
    pSilver = 'Silver Chaos'; dSilver = 'Full Silver II lobby.'
    pBalanced = 'Balanced 15k'; dBalanced = 'Solid mid-high Premier.'
    pFaceit = 'FACEIT 10 Sweat'; dFaceit = 'High-skill 25k lobby.'
    pPro = 'Tier-1 Pro Scrim'; dPro = 'Pro tier bots.'
    pSolo = 'SoloQ Mix'; dSolo = 'Realistic mix of 10k to 20k.'
    chat = 'Bot Teamchat'; off = 'Off'; on = 'On'; paced = 'Paced'; verbose = 'Verbose'
    voice = 'Native Radio Voice'; allchat = 'All-Chat'
    play = 'Play Offline Safely (-insecure)'; setup = 'Setup / Repair Sandbox'
    teamT = 'Custom T-side ranks'; teamCT = 'Custom CT-side ranks'; aim = 'Aim-Feel'
    aimHelp = '0.50 softer, 1.00 calibrated, 1.50 sharper. Changes how fast bots turn (yaw speed) and how far they see (vision distance).'
    igl = 'IGL Mode'; iglRules = 'Built-in Rules (Default)'; iglExt = 'External Local LLM (Ollama)'
    iglHint = 'External mode needs a local Ollama and tools\llm_igl\igl_bridge.py running. Without it the built-in rules are used.'
    openFolder = 'Open Sandbox Folder'; editPers = 'Edit personalities.json'
    steamOk = 'Steam CS2 untouched'; steamBad = 'Steam CS2 contains mods'; steamUnknown = 'Steam CS2 not found, not checked'
    sbOk = 'Sandbox isolated and valid'; sbNone = 'Sandbox not set up'; sbIncomplete = 'Sandbox incomplete'; sbUnsafe = 'Sandbox path is unsafe'
    cs2Ok = 'CS2 is not running'; cs2Busy = 'CS2 is running: close it first'
    launching = 'Running safety checks and starting CS2...'; launched = 'CS2 started in the offline sandbox.'; failed = 'Launch aborted'
    askImprover = 'Select the unpacked CS2-Bot-Improver folder'; askSandbox = 'Select the sandbox folder (outside any Steam library)'
    askNoImprover = 'No CS2-Bot-Improver folder selected. Repair the sandbox without copying it again?'
    setupStarted = 'Setup runs in a new window. Press Re-check Safety when it is done.'
    noSandbox = 'No valid sandbox yet. Run Setup / Repair Sandbox first.'
}
$lang['zh'] = @{
    title = 'CS2 HumanBots 启动器'; recheck = '重新检查安全状态'; tabSimple = '简单模式'; tabAdvanced = '高级'
    map = '地图'; presetHeader = '选择对局类型'
    pMatch = '匹配我的段位'; dMatch = '所有机器人使用你选择的段位。'
    pFriend = '好友五排'; dFriend = '双方混合 5k 到 25k。'
    pSilver = '白银乱斗'; dSilver = '全员白银 II。'
    pBalanced = '均衡 15k'; dBalanced = '扎实的中高分优先匹配。'
    pFaceit = 'FACEIT 10 级高强度'; dFaceit = '高水平 25k 对局。'
    pPro = '一线职业训练赛'; dPro = '职业级机器人。'
    pSolo = '单排混合'; dSolo = '真实的 10k 到 20k 混合。'
    chat = '机器人队内聊天'; off = '关闭'; on = '开启'; paced = '适中'; verbose = '频繁'
    voice = '原生无线电语音'; allchat = '全局聊天'
    play = '安全离线游玩 (-insecure)'; setup = '安装 / 修复沙盒'
    teamT = '自定义 T 方段位'; teamCT = '自定义 CT 方段位'; aim = '瞄准手感'
    aimHelp = '0.50 更柔和，1.00 标准校准，1.50 更凌厉。调整机器人的转身速度和视野距离。'
    igl = '指挥模式'; iglRules = '内置规则（默认）'; iglExt = '外部本地大模型 (Ollama)'
    iglHint = '外部模式需要本地 Ollama 并运行 tools\llm_igl\igl_bridge.py，否则使用内置规则。'
    openFolder = '打开沙盒文件夹'; editPers = '编辑 personalities.json'
    steamOk = 'Steam CS2 未被修改'; steamBad = 'Steam CS2 中存在模组'; steamUnknown = '未找到 Steam CS2，未检查'
    sbOk = '沙盒已隔离且有效'; sbNone = '尚未安装沙盒'; sbIncomplete = '沙盒不完整'; sbUnsafe = '沙盒路径不安全'
    cs2Ok = 'CS2 未在运行'; cs2Busy = 'CS2 正在运行，请先关闭'
    launching = '正在执行安全检查并启动 CS2...'; launched = '已在离线沙盒中启动 CS2。'; failed = '启动已中止'
    askImprover = '选择解压后的 CS2-Bot-Improver 文件夹'; askSandbox = '选择沙盒文件夹（不能位于任何 Steam 库内）'
    askNoImprover = '未选择 CS2-Bot-Improver 文件夹。是否在不重新复制它的情况下修复沙盒？'
    setupStarted = '安装程序在新窗口中运行。完成后请点击重新检查安全状态。'
    noSandbox = '还没有有效的沙盒。请先运行安装 / 修复沙盒。'
}
$lang['ru'] = @{
    title = 'Лаунчер CS2 HumanBots'; recheck = 'Проверить снова'; tabSimple = 'Простой режим'; tabAdvanced = 'Расширенные'
    map = 'Карта'; presetHeader = 'Выберите лобби'
    pMatch = 'Мой ранг'; dMatch = 'Все боты играют на выбранном ранге.'
    pFriend = 'Пати из 5 друзей'; dFriend = 'Смесь 5k-25k в обеих командах.'
    pSilver = 'Серебряный хаос'; dSilver = 'Всё лобби Silver II.'
    pBalanced = 'Баланс 15k'; dBalanced = 'Крепкий Premier выше среднего.'
    pFaceit = 'Потный FACEIT 10'; dFaceit = 'Сильное лобби 25k.'
    pPro = 'Про-скрим Tier-1'; dPro = 'Боты уровня профи.'
    pSolo = 'Соло-очередь'; dSolo = 'Реалистичная смесь 10k-20k.'
    chat = 'Командный чат ботов'; off = 'Выкл'; on = 'Вкл'; paced = 'Умеренный'; verbose = 'Подробный'
    voice = 'Радиокоманды голосом'; allchat = 'Общий чат'
    play = 'Безопасно играть офлайн (-insecure)'; setup = 'Установить / починить песочницу'
    teamT = 'Свои ранги за T'; teamCT = 'Свои ранги за CT'; aim = 'Ощущение прицела'
    aimHelp = '0.50 мягче, 1.00 калибровка, 1.50 резче. Меняет скорость поворота ботов и дальность их обзора.'
    igl = 'Режим капитана (IGL)'; iglRules = 'Встроенные правила (по умолчанию)'; iglExt = 'Локальная LLM (Ollama)'
    iglHint = 'Для внешнего режима нужны локальный Ollama и запущенный tools\llm_igl\igl_bridge.py. Без них работают встроенные правила.'
    openFolder = 'Открыть папку песочницы'; editPers = 'Изменить personalities.json'
    steamOk = 'Steam CS2 не изменён'; steamBad = 'В Steam CS2 есть моды'; steamUnknown = 'Steam CS2 не найден, не проверен'
    sbOk = 'Песочница изолирована и исправна'; sbNone = 'Песочница не установлена'; sbIncomplete = 'Песочница неполная'; sbUnsafe = 'Небезопасный путь песочницы'
    cs2Ok = 'CS2 не запущен'; cs2Busy = 'CS2 запущен: сначала закройте его'
    launching = 'Проверка безопасности и запуск CS2...'; launched = 'CS2 запущен в офлайн-песочнице.'; failed = 'Запуск отменён'
    askImprover = 'Выберите распакованную папку CS2-Bot-Improver'; askSandbox = 'Выберите папку песочницы (вне библиотек Steam)'
    askNoImprover = 'Папка CS2-Bot-Improver не выбрана. Починить песочницу без повторного копирования?'
    setupStarted = 'Установка идёт в новом окне. После завершения нажмите «Проверить снова».'
    noSandbox = 'Исправной песочницы нет. Сначала запустите установку.'
}
$lang['pt'] = @{
    title = 'Launcher CS2 HumanBots'; recheck = 'Verificar novamente'; tabSimple = 'Simples'; tabAdvanced = 'Avançado'
    map = 'Mapa'; presetHeader = 'Escolha um lobby'
    pMatch = 'Meu rank'; dMatch = 'Todos os bots jogam no rank escolhido.'
    pFriend = 'Time de amigos (5)'; dFriend = 'Mistura de 5k a 25k nos dois times.'
    pSilver = 'Caos Prata'; dSilver = 'Lobby inteiro Prata II.'
    pBalanced = 'Equilibrado 15k'; dBalanced = 'Premier médio-alto sólido.'
    pFaceit = 'Suor FACEIT 10'; dFaceit = 'Lobby 25k de alto nível.'
    pPro = 'Treino Pro Tier-1'; dPro = 'Bots de nível profissional.'
    pSolo = 'Mix SoloQ'; dSolo = 'Mistura realista de 10k a 20k.'
    chat = 'Chat de equipe dos bots'; off = 'Desligado'; on = 'Ligado'; paced = 'Moderado'; verbose = 'Detalhado'
    voice = 'Voz de rádio nativa'; allchat = 'Chat geral'
    play = 'Jogar offline com segurança (-insecure)'; setup = 'Instalar / reparar sandbox'
    teamT = 'Ranks personalizados TR'; teamCT = 'Ranks personalizados CT'; aim = 'Sensação da mira'
    aimHelp = '0.50 mais suave, 1.00 calibrado, 1.50 mais agressivo. Ajusta a velocidade de giro e a distância de visão dos bots.'
    igl = 'Modo IGL'; iglRules = 'Regras internas (padrão)'; iglExt = 'LLM local externo (Ollama)'
    iglHint = 'O modo externo precisa do Ollama local e de tools\llm_igl\igl_bridge.py em execução. Sem eles valem as regras internas.'
    openFolder = 'Abrir pasta do sandbox'; editPers = 'Editar personalities.json'
    steamOk = 'CS2 da Steam intacto'; steamBad = 'O CS2 da Steam contém mods'; steamUnknown = 'CS2 da Steam não encontrado, não verificado'
    sbOk = 'Sandbox isolado e válido'; sbNone = 'Sandbox não instalado'; sbIncomplete = 'Sandbox incompleto'; sbUnsafe = 'Caminho do sandbox inseguro'
    cs2Ok = 'CS2 não está aberto'; cs2Busy = 'CS2 está aberto: feche-o primeiro'
    launching = 'Verificando a segurança e abrindo o CS2...'; launched = 'CS2 aberto no sandbox offline.'; failed = 'Inicialização abortada'
    askImprover = 'Selecione a pasta extraída do CS2-Bot-Improver'; askSandbox = 'Selecione a pasta do sandbox (fora de bibliotecas Steam)'
    askNoImprover = 'Nenhuma pasta do CS2-Bot-Improver selecionada. Reparar o sandbox sem copiá-lo de novo?'
    setupStarted = 'A instalação roda em outra janela. Depois clique em Verificar novamente.'
    noSandbox = 'Ainda não há sandbox válido. Execute a instalação primeiro.'
}

# More languages live in translations.json. Without that file the four built-in ones still work.
$extraLanguages = [ordered]@{}
$translationFile = Join-Path $PSScriptRoot 'translations.json'
$translationError = ''
if (Test-Path -LiteralPath $translationFile) {
    try {
        $data = [IO.File]::ReadAllText($translationFile, [Text.Encoding]::UTF8) | ConvertFrom-Json
        foreach ($entry in $data.PSObject.Properties) {
            # Missing strings fall back to English.
            $strings = $lang['en'].Clone()
            foreach ($text in $entry.Value.strings.PSObject.Properties) { if ($text.Value) { $strings[$text.Name] = [string]$text.Value } }
            $lang[$entry.Name] = $strings
            $extraLanguages[$entry.Name] = $entry.Value
        }
    } catch { $translationError = $_.Exception.Message }
} else { $translationError = 'translations.json not found' }

# Control name -> translation key
$bind = [ordered]@{
    BtnRecheck = 'recheck'; TabSimple = 'tabSimple'; TabAdvanced = 'tabAdvanced'; LblMap = 'map'; LblPreset = 'presetHeader'
    TitleMatch = 'pMatch'; DescMatch = 'dMatch'; TitleFriend = 'pFriend'; DescFriend = 'dFriend'
    TitleSilver = 'pSilver'; DescSilver = 'dSilver'; TitleBalanced = 'pBalanced'; DescBalanced = 'dBalanced'
    TitleFaceit = 'pFaceit'; DescFaceit = 'dFaceit'; TitlePro = 'pPro'; DescPro = 'dPro'; TitleSolo = 'pSolo'; DescSolo = 'dSolo'
    LblChat = 'chat'; ChatOff = 'off'; ChatPaced = 'paced'; ChatVerbose = 'verbose'
    LblVoice = 'voice'; VoiceOn = 'on'; VoiceOff = 'off'; LblAllChat = 'allchat'; AllChatOn = 'on'; AllChatOff = 'off'
    BtnPlay = 'play'; BtnSetup = 'setup'; ChkTeamT = 'teamT'; ChkTeamCT = 'teamCT'; LblAim = 'aim'; TxtAimHelp = 'aimHelp'
    LblIgl = 'igl'; IglRules = 'iglRules'; IglExternal = 'iglExt'; TxtIglHint = 'iglHint'
    BtnOpenFolder = 'openFolder'; BtnEditPersonalities = 'editPers'
}

# ---------------------------------------------------------------- XAML
$cards = foreach ($name in $presets.Keys) {
    $checked = if ($name -eq 'Match') { ' IsChecked="True"' } else { '' }
    $extra = if ($name -eq 'Match') { '<ComboBox x:Name="CmbRank" Margin="0,8,0,0" HorizontalAlignment="Left" Width="190"/>' } else { '' }
@"
<RadioButton x:Name="Preset$name" GroupName="preset" Style="{StaticResource Card}"$checked>
  <StackPanel>
    <TextBlock x:Name="Title$name" FontWeight="Bold" FontSize="14" TextWrapping="Wrap"/>
    <TextBlock x:Name="Desc$name" Foreground="#9AA4B2" FontSize="12" TextWrapping="Wrap" Margin="0,4,0,0"/>
    $extra
  </StackPanel>
</RadioButton>
"@
}
$slotsT = (1..5 | ForEach-Object { "<ComboBox x:Name=`"CmbT$_`" Width=`"132`" Margin=`"0,0,6,0`"/>" }) -join ''
$slotsCT = (1..5 | ForEach-Object { "<ComboBox x:Name=`"CmbCT$_`" Width=`"132`" Margin=`"0,0,6,0`"/>" }) -join ''

$xaml = @"
<Window xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
        xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
        Width="760" Height="760" MinWidth="740" MinHeight="560" WindowStartupLocation="CenterScreen"
        Background="#14171C" Foreground="#E6EAF0" FontFamily="Segoe UI" FontSize="13">
  <Window.Resources>
    <Style TargetType="TextBlock"><Setter Property="VerticalAlignment" Value="Center"/></Style>
    <Style TargetType="CheckBox"><Setter Property="Foreground" Value="#E6EAF0"/></Style>
    <Style TargetType="Button">
      <Setter Property="Foreground" Value="#E6EAF0"/>
      <Setter Property="Background" Value="#2A313C"/>
      <Setter Property="Padding" Value="14,7"/>
      <Setter Property="Template">
        <Setter.Value>
          <ControlTemplate TargetType="Button">
            <Border x:Name="B" Background="{TemplateBinding Background}" CornerRadius="6" Padding="{TemplateBinding Padding}">
              <ContentPresenter HorizontalAlignment="Center" VerticalAlignment="Center"/>
            </Border>
            <ControlTemplate.Triggers>
              <Trigger Property="IsMouseOver" Value="True"><Setter TargetName="B" Property="Opacity" Value="0.85"/></Trigger>
              <Trigger Property="IsEnabled" Value="False"><Setter TargetName="B" Property="Opacity" Value="0.4"/></Trigger>
            </ControlTemplate.Triggers>
          </ControlTemplate>
        </Setter.Value>
      </Setter>
    </Style>
    <Style x:Key="Card" TargetType="RadioButton">
      <Setter Property="Foreground" Value="#E6EAF0"/>
      <Setter Property="Margin" Value="0,0,8,8"/>
      <Setter Property="Width" Value="226"/>
      <Setter Property="Template">
        <Setter.Value>
          <ControlTemplate TargetType="RadioButton">
            <Border x:Name="B" Background="#1D222A" BorderBrush="#2F3743" BorderThickness="2" CornerRadius="8" Padding="12">
              <ContentPresenter/>
            </Border>
            <ControlTemplate.Triggers>
              <Trigger Property="IsMouseOver" Value="True"><Setter TargetName="B" Property="Background" Value="#232A34"/></Trigger>
              <Trigger Property="IsKeyboardFocused" Value="True"><Setter TargetName="B" Property="BorderBrush" Value="#6B7A90"/></Trigger>
              <Trigger Property="IsChecked" Value="True"><Setter TargetName="B" Property="BorderBrush" Value="#35C26A"/></Trigger>
            </ControlTemplate.Triggers>
          </ControlTemplate>
        </Setter.Value>
      </Setter>
    </Style>
    <Style TargetType="ComboBoxItem">
      <Setter Property="Foreground" Value="#E6EAF0"/>
      <Setter Property="Template">
        <Setter.Value>
          <ControlTemplate TargetType="ComboBoxItem">
            <Border x:Name="B" Background="Transparent" Padding="8,4"><ContentPresenter/></Border>
            <ControlTemplate.Triggers>
              <Trigger Property="IsHighlighted" Value="True"><Setter TargetName="B" Property="Background" Value="#36404E"/></Trigger>
            </ControlTemplate.Triggers>
          </ControlTemplate>
        </Setter.Value>
      </Setter>
    </Style>
    <Style TargetType="ComboBox">
      <Setter Property="Foreground" Value="#E6EAF0"/>
      <Setter Property="Height" Value="28"/>
      <Setter Property="Template">
        <Setter.Value>
          <ControlTemplate TargetType="ComboBox">
            <Grid>
              <ToggleButton Focusable="False" ClickMode="Press"
                            IsChecked="{Binding IsDropDownOpen, Mode=TwoWay, RelativeSource={RelativeSource TemplatedParent}}">
                <ToggleButton.Template>
                  <ControlTemplate TargetType="ToggleButton">
                    <Border Background="#232A34" BorderBrush="#3A4451" BorderThickness="1" CornerRadius="5">
                      <Path HorizontalAlignment="Right" VerticalAlignment="Center" Margin="0,0,8,0" Data="M0,0 L4,4 L8,0" Stroke="#9AA4B2" StrokeThickness="1.5"/>
                    </Border>
                  </ControlTemplate>
                </ToggleButton.Template>
              </ToggleButton>
              <ContentPresenter IsHitTestVisible="False" Content="{TemplateBinding SelectionBoxItem}" Margin="8,0,22,0" VerticalAlignment="Center"/>
              <Popup IsOpen="{TemplateBinding IsDropDownOpen}" Placement="Bottom" AllowsTransparency="True" Focusable="False">
                <Border Background="#232A34" BorderBrush="#3A4451" BorderThickness="1" MinWidth="{TemplateBinding ActualWidth}" MaxHeight="300">
                  <ScrollViewer><ItemsPresenter/></ScrollViewer>
                </Border>
              </Popup>
            </Grid>
            <ControlTemplate.Triggers>
              <Trigger Property="IsEnabled" Value="False"><Setter Property="Opacity" Value="0.4"/></Trigger>
            </ControlTemplate.Triggers>
          </ControlTemplate>
        </Setter.Value>
      </Setter>
    </Style>
    <Style TargetType="TabItem">
      <Setter Property="Foreground" Value="#E6EAF0"/>
      <Setter Property="Template">
        <Setter.Value>
          <ControlTemplate TargetType="TabItem">
            <Border x:Name="B" BorderThickness="0,0,0,3" BorderBrush="Transparent" Padding="16,8" Background="Transparent">
              <ContentPresenter ContentSource="Header"/>
            </Border>
            <ControlTemplate.Triggers>
              <Trigger Property="IsSelected" Value="True"><Setter TargetName="B" Property="BorderBrush" Value="#35C26A"/></Trigger>
            </ControlTemplate.Triggers>
          </ControlTemplate>
        </Setter.Value>
      </Setter>
    </Style>
  </Window.Resources>
  <DockPanel Margin="16">
    <Border DockPanel.Dock="Top" Background="#1D222A" CornerRadius="8" Padding="12">
      <DockPanel>
        <StackPanel DockPanel.Dock="Right" VerticalAlignment="Top">
          <ComboBox x:Name="CmbLanguage" Width="150" Margin="0,0,0,8">
            <ComboBoxItem Content="English" Tag="en"/>
            <ComboBoxItem Content="简体中文" Tag="zh"/>
            <ComboBoxItem Content="Русский" Tag="ru"/>
            <ComboBoxItem Content="Português" Tag="pt"/>
          </ComboBox>
          <Button x:Name="BtnRecheck"/>
        </StackPanel>
        <StackPanel Margin="0,0,12,0">
          <TextBlock x:Name="StatusSteam" TextWrapping="Wrap" Margin="0,2"/>
          <TextBlock x:Name="StatusSandbox" TextWrapping="Wrap" Margin="0,2"/>
          <TextBlock x:Name="StatusCs2" TextWrapping="Wrap" Margin="0,2"/>
        </StackPanel>
      </DockPanel>
    </Border>
    <StackPanel DockPanel.Dock="Bottom" Margin="0,12,0,0">
      <TextBlock x:Name="TxtMessage" TextWrapping="Wrap" Margin="0,0,0,8" Foreground="#9AA4B2" MaxHeight="90"/>
      <DockPanel>
        <Button x:Name="BtnSetup" DockPanel.Dock="Right" Margin="12,0,0,0"/>
        <Button x:Name="BtnPlay" Background="#1F9D55" FontSize="17" FontWeight="Bold" Padding="14,12"/>
      </DockPanel>
    </StackPanel>
    <TabControl Background="Transparent" BorderThickness="0" Margin="0,8,0,0">
      <TabItem x:Name="TabSimple">
        <ScrollViewer VerticalScrollBarVisibility="Auto">
          <StackPanel Margin="0,12,0,0">
            <TextBlock x:Name="LblMap" Margin="0,0,0,4"/>
            <ComboBox x:Name="CmbMap" Width="260" HorizontalAlignment="Left"/>
            <TextBlock x:Name="LblPreset" Margin="0,14,0,8"/>
            <WrapPanel>
              $($cards -join "`n")
            </WrapPanel>
            <WrapPanel Margin="0,8,0,0">
              <StackPanel Margin="0,0,16,0">
                <TextBlock x:Name="LblChat" Margin="0,0,0,4"/>
                <ComboBox x:Name="CmbChat" Width="180">
                  <ComboBoxItem x:Name="ChatOff" Tag="0"/><ComboBoxItem x:Name="ChatPaced" Tag="1"/><ComboBoxItem x:Name="ChatVerbose" Tag="2"/>
                </ComboBox>
              </StackPanel>
              <StackPanel Margin="0,0,16,0">
                <TextBlock x:Name="LblVoice" Margin="0,0,0,4"/>
                <ComboBox x:Name="CmbVoice" Width="180"><ComboBoxItem x:Name="VoiceOn" Tag="1"/><ComboBoxItem x:Name="VoiceOff" Tag="0"/></ComboBox>
              </StackPanel>
              <StackPanel>
                <TextBlock x:Name="LblAllChat" Margin="0,0,0,4"/>
                <ComboBox x:Name="CmbAllChat" Width="180"><ComboBoxItem x:Name="AllChatOn" Tag="1"/><ComboBoxItem x:Name="AllChatOff" Tag="0"/></ComboBox>
              </StackPanel>
            </WrapPanel>
          </StackPanel>
        </ScrollViewer>
      </TabItem>
      <TabItem x:Name="TabAdvanced">
        <ScrollViewer VerticalScrollBarVisibility="Auto">
          <StackPanel Margin="0,12,0,0">
            <CheckBox x:Name="ChkTeamT" Margin="0,0,0,6"/>
            <WrapPanel>$slotsT</WrapPanel>
            <CheckBox x:Name="ChkTeamCT" Margin="0,14,0,6"/>
            <WrapPanel>$slotsCT</WrapPanel>
            <DockPanel Margin="0,20,0,4">
              <TextBlock x:Name="LblAim" Width="180"/>
              <TextBlock x:Name="TxtAimValue" DockPanel.Dock="Right" Width="40" Margin="8,0,0,0"/>
              <Slider x:Name="SldAim" Minimum="0.5" Maximum="1.5" Value="1.0" TickFrequency="0.05" IsSnapToTickEnabled="True"/>
            </DockPanel>
            <TextBlock x:Name="TxtAimHelp" Foreground="#9AA4B2" TextWrapping="Wrap"/>
            <TextBlock x:Name="LblIgl" Margin="0,20,0,4"/>
            <ComboBox x:Name="CmbIgl" Width="300" HorizontalAlignment="Left">
              <ComboBoxItem x:Name="IglRules" Tag="rules"/><ComboBoxItem x:Name="IglExternal" Tag="external"/>
            </ComboBox>
            <TextBlock x:Name="TxtIglHint" Foreground="#9AA4B2" TextWrapping="Wrap" Margin="0,4,0,0"/>
            <WrapPanel Margin="0,20,0,0">
              <Button x:Name="BtnOpenFolder" Margin="0,0,8,0"/>
              <Button x:Name="BtnEditPersonalities"/>
            </WrapPanel>
          </StackPanel>
        </ScrollViewer>
      </TabItem>
    </TabControl>
  </DockPanel>
</Window>
"@

$window = [Windows.Markup.XamlReader]::Parse($xaml)

$extraNames = @('CmbLanguage', 'StatusSteam', 'StatusSandbox', 'StatusCs2', 'TxtMessage', 'CmbMap', 'CmbRank', 'CmbChat',
    'CmbVoice', 'CmbAllChat', 'SldAim', 'TxtAimValue', 'CmbIgl') +
    @($presets.Keys | ForEach-Object { "Preset$_" }) +
    @(1..5 | ForEach-Object { "CmbT$_"; "CmbCT$_" })
$ui = @{}
$missingControls = @()
foreach ($name in @($bind.Keys) + $extraNames) {
    $control = $window.FindName($name)
    if ($control) { $ui[$name] = $control } else { $missingControls += $name }
}
if ($missingControls) { throw "Missing XAML controls: $($missingControls -join ', ')" }

# ---------------------------------------------------------------- read-only safety check
function Get-NormalizedPath([string]$Path) {
    $full = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($Path)
    return [System.IO.Path]::GetFullPath($full).TrimEnd('\')
}

function Get-SandboxMarker {
    if (-not (Test-Path -LiteralPath $configFile)) { return $null }
    try { return Get-Content -LiteralPath $configFile -Raw | ConvertFrom-Json } catch { return $null }
}

function Find-SteamCs2 {
    $libs = New-Object System.Collections.Generic.List[string]
    $steamPath = (Get-ItemProperty 'HKCU:\Software\Valve\Steam' -ErrorAction SilentlyContinue).SteamPath
    if ($steamPath) {
        $steamPath = $steamPath.Replace('/', '\')
        $libs.Add($steamPath)
        $vdf = Join-Path $steamPath 'steamapps\libraryfolders.vdf'
        if (Test-Path -LiteralPath $vdf) {
            foreach ($m in [regex]::Matches([IO.File]::ReadAllText($vdf), '"path"\s+"([^"]+)"')) {
                $libs.Add(($m.Groups[1].Value -replace '\\\\', '\'))
            }
        }
    }
    foreach ($lib in ($libs | Select-Object -Unique)) {
        $cand = Join-Path $lib 'steamapps\common\Counter-Strike Global Offensive'
        if (Test-Path -LiteralPath (Join-Path $cand 'game\bin\win64\cs2.exe')) { $cand }
    }
}

function Get-SafetyStatus {
    $marker = Get-SandboxMarker
    $steamDirs = @(Find-SteamCs2)
    if ($marker -and $marker.steamReadOnly -and (Test-Path -LiteralPath $marker.steamReadOnly)) { $steamDirs += $marker.steamReadOnly }
    $steamDirs = @($steamDirs | ForEach-Object { Get-NormalizedPath $_ } | Select-Object -Unique)

    # (a) Steam install untouched
    $steamState = 'steamUnknown'; $steamDetail = ''
    if ($steamDirs.Count) {
        $steamState = 'steamOk'
        foreach ($dir in $steamDirs) {
            $addons = Join-Path $dir 'game\csgo\addons'
            $info = Join-Path $dir 'game\csgo\gameinfo.gi'
            if (Test-Path -LiteralPath $addons) { $steamState = 'steamBad'; $steamDetail = $addons }
            elseif ((Test-Path -LiteralPath $info) -and [IO.File]::ReadAllText($info) -match 'csgo/addons/metamod') {
                $steamState = 'steamBad'; $steamDetail = $info
            }
        }
    }

    # (b) sandbox isolated and complete
    $sandbox = $null; $sandboxState = 'sbNone'; $sandboxDetail = ''
    if ($marker -and $marker.sandbox) {
        $sandbox = Get-NormalizedPath $marker.sandbox
        $sandboxState = 'sbOk'; $sandboxDetail = $sandbox
        $unsafe = $sandbox.StartsWith('\\') -or ($sandbox + '\').IndexOf('\steamapps\', [StringComparison]::OrdinalIgnoreCase) -ge 0
        foreach ($steam in $steamDirs) {
            if (($sandbox + '\').StartsWith($steam + '\', [StringComparison]::OrdinalIgnoreCase)) { $unsafe = $true }
        }
        if (-not $unsafe) {
            foreach ($rel in @('game\bin\win64', 'game\csgo\cfg', 'game\csgo\addons\counterstrikesharp\plugins\HumanBots')) {
                $current = Join-Path $sandbox $rel
                while ($current) {
                    if ((Test-Path -LiteralPath $current) -and ((Get-Item -LiteralPath $current -Force).Attributes -band [IO.FileAttributes]::ReparsePoint)) { $unsafe = $true }
                    $current = [System.IO.Path]::GetDirectoryName($current)
                }
            }
        }
        if ($unsafe) { $sandboxState = 'sbUnsafe' }
        else {
            foreach ($rel in @('game\bin\win64\cs2.exe',
                    'game\csgo\addons\counterstrikesharp\plugins\HumanBots\HumanBots.dll',
                    'game\csgo\addons\counterstrikesharp\plugins\HumanBots\personalities.json')) {
                if (-not (Test-Path -LiteralPath (Join-Path $sandbox $rel))) { $sandboxState = 'sbIncomplete'; $sandboxDetail = Join-Path $sandbox $rel }
            }
        }
    }

    # (c) no running CS2
    $cs2State = if (Get-Process cs2 -ErrorAction SilentlyContinue) { 'cs2Busy' } else { 'cs2Ok' }

    return [pscustomobject]@{
        Steam = $steamState; SteamDetail = $steamDetail; SteamDirs = $steamDirs
        Sandbox = $sandboxState; SandboxDetail = $sandboxDetail; SandboxDir = $sandbox
        Cs2 = $cs2State
    }
}

# ---------------------------------------------------------------- UI logic
$script:current = 'en'
$script:status = $null
$brushes = New-Object Windows.Media.BrushConverter

function Get-Text([string]$Key) { return $lang[$script:current][$Key] }

function Set-StatusLine($Block, [string]$Key, [string]$Detail, [bool]$Good) {
    $mark = if ($Good) { [char]0x2714 } else { [char]0x2716 }
    $text = "$mark  $(Get-Text $Key)"
    if ($Detail) { $text += "  ($Detail)" }
    $Block.Text = $text
    $Block.Foreground = $brushes.ConvertFromString($(if ($Good) { '#35C26A' } else { '#F0655B' }))
}

function Show-Status {
    $s = $script:status
    Set-StatusLine $ui.StatusSteam $s.Steam $s.SteamDetail ($s.Steam -eq 'steamOk')
    Set-StatusLine $ui.StatusSandbox $s.Sandbox $s.SandboxDetail ($s.Sandbox -eq 'sbOk')
    Set-StatusLine $ui.StatusCs2 $s.Cs2 '' ($s.Cs2 -eq 'cs2Ok')
    $ui.BtnPlay.IsEnabled = ($s.Sandbox -eq 'sbOk' -and $s.Cs2 -eq 'cs2Ok')
}

function Update-Status {
    $script:status = Get-SafetyStatus
    Show-Status
}

function Set-Language([string]$Code) {
    $script:current = $Code
    $window.FlowDirection = if ($Code -eq 'ar') { 'RightToLeft' } else { 'LeftToRight' }
    $window.Title = Get-Text 'title'
    foreach ($name in $bind.Keys) {
        $control = $ui[$name]
        $text = Get-Text $bind[$name]
        if ($control -is [Windows.Controls.TextBlock]) { $control.Text = $text }
        elseif ($control -is [Windows.Controls.TabItem]) { $control.Header = $text }
        else { $control.Content = $text }
    }
    # The closed combo box keeps a copy of the old item text until it is reselected.
    foreach ($combo in @($ui.CmbChat, $ui.CmbVoice, $ui.CmbAllChat, $ui.CmbIgl)) {
        $index = $combo.SelectedIndex
        $combo.SelectedIndex = -1
        $combo.SelectedIndex = $index
    }
    $ui.TxtMessage.Text = ''
    if ($script:status) { Show-Status }
}

function Add-RankItems($Combo, [string]$Selected, [switch]$Short) {
    foreach ($id in $ranks.Keys) {
        $item = New-Object Windows.Controls.ComboBoxItem
        $item.Content = if ($Short) { $ranks[$id] -replace '^Master Guardian', 'MG' } else { "$($ranks[$id]) ($id)" }
        $item.ToolTip = "$($ranks[$id]) ($id)"
        $item.Tag = $id
        $null = $Combo.Items.Add($item)
        if ($id -eq $Selected) { $Combo.SelectedItem = $item }
    }
}

function Add-Maps {
    $names = New-Object System.Collections.Generic.List[string]
    $names.AddRange([string[]]$activeDuty)
    $marker = Get-SandboxMarker
    if ($marker -and $marker.sandbox) {
        $dir = Join-Path $marker.sandbox 'game\csgo\maps'
        if (Test-Path -LiteralPath $dir) {
            Get-ChildItem -LiteralPath $dir -Filter '*.vpk' -File |
                ForEach-Object { $_.BaseName } |
                Where-Object { $_ -match '^[a-zA-Z0-9_\-]+\z' -and $_ -notmatch '(_vanity|_preview|_dir|_\d{3})\z|^(lobby_mapveto|graphics_settings)\z' } |
                Sort-Object |
                ForEach-Object { if ($names -notcontains $_) { $names.Add($_) } }
        }
    }
    $previous = $ui.CmbMap.SelectedItem
    $ui.CmbMap.Items.Clear()
    foreach ($n in $names) {
        $item = New-Object Windows.Controls.ComboBoxItem
        $item.Content = $n
        $item.Tag = $n
        $null = $ui.CmbMap.Items.Add($item)
        if ($previous -and $previous.Tag -eq $n) { $ui.CmbMap.SelectedItem = $item }
    }
    if (-not $ui.CmbMap.SelectedItem) { $ui.CmbMap.SelectedIndex = 0 }
}

function Get-LaunchArguments {
    $preset = ''
    foreach ($name in $presets.Keys) { if ($ui["Preset$name"].IsChecked) { $preset = $presets[$name] } }
    $result = @('-Map', $ui.CmbMap.SelectedItem.Tag)
    if ($preset) { $result += @('-Preset', $preset) }
    else { $result += @('-Rank', $ui.CmbRank.SelectedItem.Tag) }
    if ($ui.ChkTeamT.IsChecked) { $result += @('-TeamT', ((1..5 | ForEach-Object { $ui["CmbT$_"].SelectedItem.Tag }) -join ',')) }
    if ($ui.ChkTeamCT.IsChecked) { $result += @('-TeamCT', ((1..5 | ForEach-Object { $ui["CmbCT$_"].SelectedItem.Tag }) -join ',')) }
    $result += @(
        '-Chat', $ui.CmbChat.SelectedItem.Tag,
        '-Voice', $ui.CmbVoice.SelectedItem.Tag,
        '-AllChat', $ui.CmbAllChat.SelectedItem.Tag,
        '-AimFeel', $ui.SldAim.Value.ToString('0.00', [Globalization.CultureInfo]::InvariantCulture),
        '-IglMode', $ui.CmbIgl.SelectedItem.Tag,
        '-Lang', $(switch ($script:current) { 'zh' { 'zh-CN' } 'pt' { 'pt-BR' } default { $script:current } }))
    return $result
}

function Join-CommandLine([string[]]$Arguments) {
    return ($Arguments | ForEach-Object {
        if ($_ -match '[\s"]' -or $_.EndsWith('\')) { '"' + ($_ -replace '(\\+)$', '$1$1') + '"' } else { $_ }
    }) -join ' '
}

function Invoke-Launch {
    $ui.BtnPlay.IsEnabled = $false
    $ui.TxtMessage.Text = Get-Text 'launching'
    $window.Dispatcher.Invoke([Action] {}, [Windows.Threading.DispatcherPriority]::Background)
    $info = New-Object Diagnostics.ProcessStartInfo
    $info.FileName = $powershellExe
    $info.Arguments = Join-CommandLine (@('-NoProfile', '-ExecutionPolicy', 'Bypass', '-File', $launchScript) + (Get-LaunchArguments))
    $info.UseShellExecute = $false
    $info.CreateNoWindow = $true
    $info.RedirectStandardOutput = $true
    $info.RedirectStandardError = $true
    $process = [Diagnostics.Process]::Start($info)
    $stdout = $process.StandardOutput.ReadToEndAsync()
    $stderr = $process.StandardError.ReadToEndAsync()
    $process.WaitForExit()
    Update-Status
    if ($process.ExitCode -eq 0) {
        $ui.TxtMessage.Text = Get-Text 'launched'
        $ui.BtnPlay.IsEnabled = $false
    } else {
        $detail = "$($stderr.Result)`n$($stdout.Result)".Trim()
        $ui.TxtMessage.Text = Get-Text 'failed'
        $null = [Windows.MessageBox]::Show($window, $detail, (Get-Text 'failed'), 'OK', 'Error')
    }
}

function Select-Folder([string]$Description, [string]$Initial) {
    $dialog = New-Object System.Windows.Forms.FolderBrowserDialog
    $dialog.Description = $Description
    if ($Initial -and (Test-Path -LiteralPath $Initial)) { $dialog.SelectedPath = $Initial }
    if ($dialog.ShowDialog() -eq [System.Windows.Forms.DialogResult]::OK) { return $dialog.SelectedPath }
    return $null
}

function Invoke-Setup {
    $improver = Select-Folder (Get-Text 'askImprover') ''
    if (-not $improver -and [Windows.MessageBox]::Show($window, (Get-Text 'askNoImprover'), (Get-Text 'setup'), 'YesNo', 'Question') -ne 'Yes') { return }
    $marker = Get-SandboxMarker
    $initial = if ($marker) { $marker.sandbox } else { $env:LOCALAPPDATA }
    $sandbox = Select-Folder (Get-Text 'askSandbox') $initial
    if (-not $sandbox) { return }
    # The dialog cannot preselect a missing default, so keep a picked %LOCALAPPDATA% clean.
    if ($sandbox.TrimEnd('\') -eq $env:LOCALAPPDATA.TrimEnd('\')) { $sandbox = Join-Path $sandbox 'cs2-human-bots\sandbox' }
    $arguments = @('-NoProfile', '-NoExit', '-ExecutionPolicy', 'Bypass', '-File', $installScript, '-SandboxDir', $sandbox)
    if ($improver) { $arguments += @('-BotImproverDir', $improver) }
    Start-Process -FilePath $powershellExe -ArgumentList (Join-CommandLine $arguments)
    $ui.TxtMessage.Text = Get-Text 'setupStarted'
}

function Get-ValidSandbox {
    Update-Status
    if ($script:status.Sandbox -in @('sbOk', 'sbIncomplete')) { return $script:status.SandboxDir }
    $ui.TxtMessage.Text = Get-Text 'noSandbox'
    return $null
}

function Invoke-Guarded([scriptblock]$Action) {
    try { & $Action }
    catch {
        $null = [Windows.MessageBox]::Show($window, $_.Exception.Message, (Get-Text 'title'), 'OK', 'Error')
        Update-Status
    }
}

# ---------------------------------------------------------------- initial state and events
Add-RankItems $ui.CmbRank 'p15k'
foreach ($i in 1..5) {
    Add-RankItems $ui["CmbT$i"] 'p15k' -Short
    Add-RankItems $ui["CmbCT$i"] 'p15k' -Short
    $ui["CmbT$i"].IsEnabled = $false
    $ui["CmbCT$i"].IsEnabled = $false
}
Add-Maps
$ui.CmbChat.SelectedIndex = 1
$ui.CmbVoice.SelectedIndex = 0
$ui.CmbAllChat.SelectedIndex = 0
$ui.CmbIgl.SelectedIndex = 0
$ui.TxtAimValue.Text = '1.00'

$systemLanguage = [Globalization.CultureInfo]::CurrentUICulture.TwoLetterISOLanguageName
if (-not $lang.ContainsKey($systemLanguage)) { $systemLanguage = 'en' }

foreach ($code in $extraLanguages.Keys) {
    $item = New-Object Windows.Controls.ComboBoxItem
    $item.Content = $extraLanguages[$code].name
    $item.Tag = $code
    $null = $ui.CmbLanguage.Items.Add($item)
}
$ui.CmbLanguage.Add_SelectionChanged({ Set-Language $ui.CmbLanguage.SelectedItem.Tag })
foreach ($item in $ui.CmbLanguage.Items) { if ($item.Tag -eq $systemLanguage) { $ui.CmbLanguage.SelectedItem = $item } }

$ui.ChkTeamT.Add_Click({ foreach ($i in 1..5) { $ui["CmbT$i"].IsEnabled = [bool]$ui.ChkTeamT.IsChecked } })
$ui.ChkTeamCT.Add_Click({ foreach ($i in 1..5) { $ui["CmbCT$i"].IsEnabled = [bool]$ui.ChkTeamCT.IsChecked } })
$ui.SldAim.Add_ValueChanged({ $ui.TxtAimValue.Text = $ui.SldAim.Value.ToString('0.00', [Globalization.CultureInfo]::InvariantCulture) })
$ui.CmbRank.Add_DropDownOpened({ $ui.PresetMatch.IsChecked = $true })
$ui.BtnRecheck.Add_Click({ Invoke-Guarded { Add-Maps; Update-Status } })
$ui.BtnPlay.Add_Click({ Invoke-Guarded { Invoke-Launch } })
$ui.BtnSetup.Add_Click({ Invoke-Guarded { Invoke-Setup } })
$ui.BtnOpenFolder.Add_Click({ Invoke-Guarded {
    $dir = Get-ValidSandbox
    if ($dir) { Start-Process -FilePath 'explorer.exe' -ArgumentList "`"$dir`"" }
} })
$ui.BtnEditPersonalities.Add_Click({ Invoke-Guarded {
    $dir = Get-ValidSandbox
    if ($dir) {
        $file = Join-Path $dir 'game\csgo\addons\counterstrikesharp\plugins\HumanBots\personalities.json'
        if (Test-Path -LiteralPath $file) { Start-Process -FilePath 'notepad.exe' -ArgumentList "`"$file`"" }
        else { $ui.TxtMessage.Text = Get-Text 'noSandbox' }
    }
} })

# ---------------------------------------------------------------- self test
if ($SelfTest) {
    $failures = @()
    Write-Output "OK   XAML parsed, $($ui.Count) named controls found"
    $reference = @($lang['en'].Keys | Sort-Object)
    if ($translationError) { $failures += "extra languages: $translationError" }
    foreach ($code in @('en', 'zh', 'ru', 'pt') + @($extraLanguages.Keys)) {
        # Read the file entry itself, because $lang already has the English fallback filled in.
        if ($extraLanguages.Contains($code)) {
            $keys = @($extraLanguages[$code].strings.PSObject.Properties.Name)
        } else { $keys = @($lang[$code].Keys) }
        $gaps = @($reference | Where-Object { $keys -notcontains $_ -or -not $lang[$code][$_] }) +
                @($keys | Where-Object { $reference -notcontains $_ }) +
                @($bind.Values | Where-Object { $keys -notcontains $_ })
        if ($gaps) { $failures += "language $code differs: $($gaps -join ', ')" }
        else { Set-Language $code; Write-Output "OK   language $code ($($keys.Count) strings) applied" }
    }
    foreach ($file in @($launchScript, $installScript)) {
        if (-not (Test-Path -LiteralPath $file)) { $failures += "missing $file" }
    }
    $known = (Get-Command $launchScript).Parameters.Keys
    foreach ($name in $presets.Keys) {
        $ui["Preset$name"].IsChecked = $true
        $ui.ChkTeamT.IsChecked = $true
        $arguments = Get-LaunchArguments
        $unknown = @($arguments | Where-Object { $_ -match '^-[A-Za-z]' -and $known -notcontains $_.Substring(1) })
        if ($unknown) { $failures += "preset $name uses unknown parameters: $($unknown -join ' ')" }
    }
    Write-Output "OK   launch arguments built for $($presets.Count) presets"
    try {
        $script:status = Get-SafetyStatus
        Show-Status
        Write-Output "OK   safety check ran: steam=$($script:status.Steam) sandbox=$($script:status.Sandbox) cs2=$($script:status.Cs2)"
    } catch { $failures += "safety check failed: $($_.Exception.Message)" }
    Write-Output "OK   maps listed: $($ui.CmbMap.Items.Count)"
    if ($failures) {
        $failures | ForEach-Object { Write-Output "FAIL $_" }
        exit 1
    }
    Write-Output 'SELFTEST PASSED'
    exit 0
}

Update-Status
$null = $window.ShowDialog()

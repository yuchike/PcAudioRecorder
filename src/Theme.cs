using System;
using System.IO;

namespace PcRecorder
{
    static class Theme
    {
        public static readonly string Folder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyMusic), "PC音声レコーダー");
        public const string Styles = @"
    <Style x:Key='Base' TargetType='Button'>
      <Setter Property='Cursor' Value='Hand'/>
      <Setter Property='Template'><Setter.Value>
        <ControlTemplate TargetType='Button'>
          <Border x:Name='b' Background='{TemplateBinding Background}' BorderBrush='{TemplateBinding BorderBrush}' BorderThickness='{TemplateBinding BorderThickness}' CornerRadius='6' Padding='{TemplateBinding Padding}'>
            <ContentPresenter HorizontalAlignment='Center' VerticalAlignment='Center'/>
          </Border>
          <ControlTemplate.Triggers>
            <Trigger Property='IsMouseOver' Value='True'><Setter TargetName='b' Property='Opacity' Value='0.88'/></Trigger>
            <Trigger Property='IsKeyboardFocused' Value='True'><Setter TargetName='b' Property='BorderBrush' Value='#1C2430'/><Setter TargetName='b' Property='BorderThickness' Value='2'/></Trigger>
            <Trigger Property='IsEnabled' Value='False'><Setter TargetName='b' Property='Opacity' Value='0.45'/></Trigger>
          </ControlTemplate.Triggers>
        </ControlTemplate>
      </Setter.Value></Setter>
    </Style>
    <Style x:Key='Small' TargetType='Button' BasedOn='{StaticResource Base}'>
      <Setter Property='Background' Value='White'/><Setter Property='BorderBrush' Value='#C5CAD3'/>
      <Setter Property='BorderThickness' Value='1'/><Setter Property='Padding' Value='12,5'/><Setter Property='Margin' Value='8,0,0,0'/>
    </Style>
    <Style TargetType='ComboBox'><Setter Property='Height' Value='32'/><Setter Property='VerticalContentAlignment' Value='Center'/><Setter Property='Margin' Value='0,0,0,10'/></Style>
";
    }
}

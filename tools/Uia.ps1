<#
.SYNOPSIS
  Minimal UI Automation helpers for driving BubbyBeam without moving the real mouse.
  Dot-source:  . .\tools\Uia.ps1
#>
Add-Type -AssemblyName UIAutomationClient, UIAutomationTypes

function Get-BbWindow([int] $ProcessId) {
    $cond = New-Object System.Windows.Automation.AndCondition(
        (New-Object System.Windows.Automation.PropertyCondition([System.Windows.Automation.AutomationElement]::ProcessIdProperty, $ProcessId)),
        (New-Object System.Windows.Automation.PropertyCondition([System.Windows.Automation.AutomationElement]::NameProperty, 'BubbyBeam')))
    [System.Windows.Automation.AutomationElement]::RootElement.FindFirst([System.Windows.Automation.TreeScope]::Children, $cond)
}

function Find-BbElement($Root, [string] $Name) {
    $cond = New-Object System.Windows.Automation.PropertyCondition([System.Windows.Automation.AutomationElement]::NameProperty, $Name)
    $el = $Root.FindFirst([System.Windows.Automation.TreeScope]::Descendants, $cond)
    if ($null -eq $el) { throw "UI element '$Name' not found" }
    $el
}

function Invoke-BbElement($Root, [string] $Name) {
    $el = Find-BbElement $Root $Name
    $p = $null
    if ($el.TryGetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern, [ref]$p)) { $p.Invoke(); return }
    if ($el.TryGetCurrentPattern([System.Windows.Automation.SelectionItemPattern]::Pattern, [ref]$p)) { $p.Select(); return }
    if ($el.TryGetCurrentPattern([System.Windows.Automation.TogglePattern]::Pattern, [ref]$p)) { $p.Toggle(); return }
    throw "UI element '$Name' cannot be invoked"
}

function Find-BbText($Root, [string] $Contains) {
    $all = $Root.FindAll([System.Windows.Automation.TreeScope]::Descendants, [System.Windows.Automation.Condition]::TrueCondition)
    foreach ($e in $all) { if ($e.Current.Name -like "*$Contains*") { return $e.Current.Name } }
    $null
}

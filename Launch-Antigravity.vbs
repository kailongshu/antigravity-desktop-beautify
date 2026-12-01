Set fso = CreateObject("Scripting.FileSystemObject")
Set sh  = CreateObject("WScript.Shell")

rootDir = fso.GetParentFolderName(WScript.ScriptFullName)
distDir = rootDir & "\dist-prism"
exePath = distDir & "\AntigravityDesktopBeautify.exe"
newExe  = distDir & "\AntigravityDesktopBeautify.new.exe"

' If a staged update exists and old process isn't running, swap it in cleanly
If fso.FileExists(newExe) Then
    On Error Resume Next
    fso.CopyFile newExe, exePath, True
    If Err.Number = 0 Then fso.DeleteFile newExe, True
    On Error GoTo 0
End If

' 1. Launch Antigravity Desktop (prefer proxy-launcher.cmd if user configured one)
proxyCmd = sh.ExpandEnvironmentStrings("%APPDATA%\Antigravity\proxy-launcher.cmd")
agExe    = sh.ExpandEnvironmentStrings("%LOCALAPPDATA%\Programs\antigravity\Antigravity.exe")
If fso.FileExists(proxyCmd) Then
    sh.Run "cmd.exe /d /c """"" & proxyCmd & """""", 0, False
ElseIf fso.FileExists(agExe) Then
    sh.Run """" & agExe & """", 1, False
End If

' 2. Launch AntigravityDesktopBeautify in follow-lifecycle mode (auto-exits when Antigravity closes)
If fso.FileExists(exePath) Then
    sh.Run """" & exePath & """ --follow-lifecycle", 0, False
End If

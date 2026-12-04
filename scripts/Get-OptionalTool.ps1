param(
    [Parameter(Mandatory, Position = 0)]
    [string]$Name
)

$application = Get-Command -Name $Name -CommandType Application -ErrorAction Ignore |
    Select-Object -First 1

[pscustomobject]@{
    Name = $Name
    Available = ($null -ne $application)
    Path = if ($null -ne $application) { $application.Path }
}

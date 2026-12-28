# 生成内置词书种子数据（雅思 + 商务英语），数据来源：
# 1. 《雅思词汇真经》刘洪波（wenhao-Li111/ielts-vocabulary-cards）
# 2. 《雅思词汇词根+联想记忆法：乱序便携版》（sxwang1991/ielts-word-list）
# 3. 《剑桥商务英语 BEC 词汇》（FoyFan/BECVocab）
# 4. 《雅思阅读考点词 538 / 同义替换》（hefengxian/my-ielts）
# 5. 《雅思听力同义替换 179》（hefengxian/my-ielts）
#
# 用法：pwsh scripts/build-seed-data.ps1

$ErrorActionPreference = 'Stop'
$ProgressPreference = 'SilentlyContinue'

$repoRoot = Split-Path -Parent $PSScriptRoot
$cacheDir = Join-Path $env:TEMP 'shiyu_seed_sources'
$seedDir = Join-Path $repoRoot 'src/Shiyu.Infrastructure/Data/Seed'
$synonymDir = Join-Path $repoRoot 'src/Shiyu.Application/Lexicon/Data'
New-Item -ItemType Directory -Force -Path $cacheDir, $seedDir, $synonymDir | Out-Null

function Get-Cached([string]$url, [string]$name) {
    $path = Join-Path $cacheDir $name
    if (-not (Test-Path $path) -or (Get-Item $path).Length -lt 100) {
        Invoke-WebRequest -Uri $url -OutFile $path -TimeoutSec 120 -UseBasicParsing
    }
    return $path
}

function Clean-Phonetic([string]$p) {
    if ([string]::IsNullOrWhiteSpace($p)) { return '' }
    return (($p.Trim().Trim('/', '[', ']', ' ')) -replace '\s+', ' ')
}

function Get-Difficulty([string]$word) {
    $len = ($word -replace '[^A-Za-z]', '').Length
    if ($len -le 4) { return 2 } elseif ($len -le 7) { return 3 } elseif ($len -le 10) { return 4 } else { return 5 }
}

function Write-SeedJson([string]$path, $object) {
    $json = $object | ConvertTo-Json -Depth 8 -Compress
    [System.IO.File]::WriteAllText($path, $json, (New-Object System.Text.UTF8Encoding($false)))
    Write-Host ("  -> {0} ({1:N0} bytes, {2} words)" -f (Split-Path -Leaf $path), (Get-Item $path).Length, $object.words.Count)
}

$posPattern = '\b(n|v|vt|vi|adj|adv|prep|conj|pron|num|art|int|interj|excl|aux)\.'

# ---------- 同义替换语料 ----------
$synonymMap = [System.Collections.Generic.Dictionary[string, object]]::new([System.StringComparer]::OrdinalIgnoreCase)

$readingPath = Get-Cached 'https://raw.githubusercontent.com/hefengxian/my-ielts/master/src/pages/reading/reading538words.js' 'reading538words.js'
$readingRaw = Get-Content $readingPath -Raw -Encoding UTF8
$readingGroups = $readingRaw.Substring($readingRaw.IndexOf('[')).Trim() | ConvertFrom-Json

$reading538 = [System.Collections.Generic.List[object]]::new()
foreach ($group in $readingGroups) {
    $groupNo = 1
    if ($group.title -match '第\s*(\d+)\s*类') { $groupNo = [int]$Matches[1] }
    foreach ($w in $group.words) {
        $spelling = ([string]$w[1]).Trim().TrimEnd('*').Trim()
        if ([string]::IsNullOrWhiteSpace($spelling)) { continue }
        $pos = @(); if ($w[2]) { $pos = @($w[2] | Where-Object { $_ }) }
        $meanings = @(); if ($w[3]) { $meanings = @($w[3] | Where-Object { $_ }) }
        $syns = @()
        if ($w[4]) { $syns = @($w[4] | Where-Object { $_ } | ForEach-Object { ([string]$_).Trim() } | Where-Object { $_ }) }
        $meaning = ($meanings -join '；').Trim()
        $reading538.Add([ordered]@{
            spelling = $spelling
            phoneticUk = ''
            phoneticUs = ''
            partOfSpeech = ($pos -join '/')
            meaningCn = $meaning
            exampleEn = ''
            exampleCn = ''
            mnemonic = [string]$w[5]
            collocation = ''
            synonyms = ($syns -join ' / ')
            difficulty = if ($groupNo -eq 1) { 3 } else { 4 }
            tags = "雅思,阅读,同义替换,第${groupNo}类考点词"
        })
        if ($syns.Count -gt 0 -and -not $synonymMap.ContainsKey($spelling)) {
            $synonymMap[$spelling] = [ordered]@{
                word = $spelling
                partOfSpeech = ($pos -join '/')
                meaningCn = $meaning
                synonyms = $syns
                source = "雅思阅读538（第${groupNo}类考点词）"
            }
        }
    }
}

$listeningPath = Get-Cached 'https://raw.githubusercontent.com/hefengxian/my-ielts/master/src/pages/ielts/listening179.json' 'listening179.json'
$listeningData = (Get-Content $listeningPath -Raw -Encoding UTF8) | ConvertFrom-Json
$listening179 = [System.Collections.Generic.List[object]]::new()
foreach ($item in $listeningData) {
    $spelling = ([string]$item.word).Trim()
    if ([string]::IsNullOrWhiteSpace($spelling)) { continue }
    $syns = @($item.replace | ForEach-Object { ([string]$_).Trim() } | Where-Object { $_ })
    $listening179.Add([ordered]@{
        spelling = $spelling
        phoneticUk = ''
        phoneticUs = ''
        partOfSpeech = ([string]$item.type).Trim()
        meaningCn = ([string]$item.meaning).Trim()
        exampleEn = ''
        exampleCn = ''
        mnemonic = ''
        collocation = ''
        synonyms = ($syns -join ' / ')
        difficulty = 3
        tags = '雅思,听力,同义替换'
    })
    if ($syns.Count -gt 0 -and -not $synonymMap.ContainsKey($spelling)) {
        $synonymMap[$spelling] = [ordered]@{
            word = $spelling
            partOfSpeech = ([string]$item.type).Trim()
            meaningCn = ([string]$item.meaning).Trim()
            synonyms = $syns
            source = '雅思听力179同义替换'
        }
    }
}

# ---------- 1. 雅思词汇真经 ----------
Write-Host 'Parsing 雅思词汇真经 ...'
$zhenjingPath = Get-Cached 'https://raw.githubusercontent.com/wenhao-Li111/ielts-vocabulary-cards/main/dist/book-data.js' 'zhenjing-book-data.js'
$zhenjingRaw = Get-Content $zhenjingPath -Raw -Encoding UTF8
$zhenjing = ($zhenjingRaw.Substring($zhenjingRaw.IndexOf('{')).TrimEnd().TrimEnd(';')) | ConvertFrom-Json
$chapterTitles = @{}
foreach ($ch in $zhenjing.chapters) { $chapterTitles[[int]$ch.id] = [string]$ch.title }

$zhenjingSeen = @{}
$zhenjingWords = [System.Collections.Generic.List[object]]::new()
foreach ($entry in $zhenjing.entries) {
    $spelling = ([string]$entry.word).Trim()
    if ($spelling -notmatch "^[A-Za-z][A-Za-z\-' ]{0,40}$") { continue }
    $key = $spelling.ToLowerInvariant()
    if ($zhenjingSeen.ContainsKey($key)) { continue }
    $zhenjingSeen[$key] = $true

    $meanings = @(); $examples = @(); $collocations = @(); $notes = @()
    foreach ($c in $entry.content) {
        $t = [string]$c.type
        $text = ([string]$c.text).Trim()
        if ([string]::IsNullOrWhiteSpace($text)) { continue }
        if ($t -eq 'meaning') { $meanings += $text }
        elseif ($t -eq 'example') { $examples += $text }
        elseif ($t -eq 'collocation') { $collocations += $text }
        elseif ($t -eq 'memory' -or $t -eq 'note') { $notes += $text }
    }

    $posFound = [System.Collections.Generic.List[string]]::new()
    $meaningParts = @()
    foreach ($m in $meanings) {
        foreach ($match in [regex]::Matches($m, $posPattern, 'IgnoreCase')) {
            $token = $match.Groups[0].Value.ToLowerInvariant()
            if (-not $posFound.Contains($token)) { $posFound.Add($token) }
        }
        $cleaned = [regex]::Replace($m, $posPattern, ' ', 'IgnoreCase')
        $cleaned = ($cleaned -replace '\s+', ' ').Trim().Trim('；', ';', '，', ',', ' ')
        if ($cleaned.Length -gt 0) { $meaningParts += $cleaned }
    }
    $meaningCn = ($meaningParts -join '；').Trim()
    if ([string]::IsNullOrWhiteSpace($meaningCn)) { $meaningCn = ($meanings -join '；').Trim() }

    $exampleEn = ''; $exampleCn = ''
    if ($examples.Count -gt 0) {
        $ex = $examples[0]
        $mCjk = [regex]::Match($ex, '[\u4e00-\u9fff]')
        if ($mCjk.Success -and $mCjk.Index -gt 0) {
            $exampleEn = $ex.Substring(0, $mCjk.Index).Trim()
            $exampleCn = $ex.Substring($mCjk.Index).Trim()
        } else { $exampleEn = $ex.Trim() }
    }

    $chapterId = 0; if ($entry.chapter) { $chapterId = [int]$entry.chapter }
    $chapterTitle = ''; if ($chapterTitles.ContainsKey($chapterId)) { $chapterTitle = $chapterTitles[$chapterId] }
    $tags = '雅思,真经'; if ($chapterTitle) { $tags += ",$chapterTitle" }
    $synText = ''; if ($synonymMap.ContainsKey($spelling)) { $synText = (@($synonymMap[$spelling].synonyms) -join ' / ') }

    $zhenjingWords.Add([ordered]@{
        spelling = $spelling
        phoneticUk = (Clean-Phonetic ([string]$entry.phonetic))
        phoneticUs = (Clean-Phonetic ([string]$entry.phonetic))
        partOfSpeech = ($posFound -join '/')
        meaningCn = $meaningCn
        exampleEn = $exampleEn
        exampleCn = $exampleCn
        mnemonic = ($notes -join '；')
        collocation = ($collocations -join '；')
        synonyms = $synText
        difficulty = (Get-Difficulty $spelling)
        tags = $tags
    })
}
Write-Host ("  真经 words: {0}" -f $zhenjingWords.Count)
Write-SeedJson (Join-Path $seedDir '01-ielts-zhenjing.json') ([ordered]@{
    id = 'book_ielts_zhenjing'; slug = 'ielts-zhenjing'; title = '雅思词汇真经'
    description = '刘洪波《雅思词汇真经》按 22 个雅思话题章节编排，含音标、释义、真题例句、固定搭配与词根记忆，覆盖听说读写核心词。'
    level = '雅思核心'; tags = '雅思,真经,听说读写'; words = $zhenjingWords
})

# ---------- 2. 雅思词汇词根+联想（乱序便携版） ----------
Write-Host 'Parsing 雅思词根+联想乱序版 ...'
$rootSeen = @{}
$rootWords = [System.Collections.Generic.List[object]]::new()
for ($i = 1; $i -le 24; $i++) {
    $fileName = 'word-list-{0:D2}.yaml' -f $i
    $path = Get-Cached "https://raw.githubusercontent.com/sxwang1991/ielts-word-list/main/$fileName" $fileName
    $lines = Get-Content $path -Encoding UTF8
    $blocks = @(); $curBlock = $null
    foreach ($line in $lines) {
        if ($line -match '^\s*#') { continue }
        if ($line -match '^([^\s][^:]*?):\s*$') {
            if ($curBlock) { $blocks += $curBlock }
            $curBlock = @{ key = $Matches[1].Trim(); lines = @() }
            continue
        }
        if ($curBlock) { $curBlock.lines += $line }
    }
    if ($curBlock) { $blocks += $curBlock }

    foreach ($block in $blocks) {
        $spelling = $block.key.Trim()
        if ($spelling -notmatch "^[A-Za-z][A-Za-z\-' ]{0,40}$") { continue }
        $title = ''; $example = ''; $inTextBlock = $false; $textBlockLines = @()
        foreach ($bl in $block.lines) {
            if ($bl -match '^\s{1,4}title:\s*(.*)$') { $title = $Matches[1].Trim(); $inTextBlock = $false; continue }
            if ($bl -match '^\s{1,4}example:\s*(.*)$') { $example = $Matches[1].Trim(); $inTextBlock = $false; continue }
            if ($bl -match '^\s{1,4}text:\s*\|\s*$') { $inTextBlock = $true; continue }
            if ($bl -match '^\s{1,4}text:\s*(.+)$') { $textBlockLines += $Matches[1].Trim(); $inTextBlock = $false; continue }
            if ($inTextBlock -and $bl -match '^\s{4,}(.*)$') {
                $t = $Matches[1].Trim(); if ($t.Length -gt 0) { $textBlockLines += $t }
            }
        }
        if ($title) { $spelling = $title }
        if ($spelling -notmatch "^[A-Za-z][A-Za-z\-' ]{0,40}$") { continue }
        $key = $spelling.ToLowerInvariant()
        if ($rootSeen.ContainsKey($key)) { continue }
        if ($textBlockLines.Count -eq 0) { continue }
        $rootSeen[$key] = $true

        $textContent = ($textBlockLines -join ' ')
        $phonetic = ''
        $mPh = [regex]::Match($textContent, '\[([^\]]+)\]')
        if ($mPh.Success) { $phonetic = Clean-Phonetic $mPh.Groups[1].Value }

        $joined = $textContent.Replace('__', '')
        $joined = ($joined -replace '\s+', ' ').Trim()
        $posList = @()
        foreach ($match in [regex]::Matches($joined, '\b(a|ad|n|v|vt|vi|adj|adv|prep|conj|pron|num|art|int|interj|excl|aux)\.', 'IgnoreCase')) {
            $tok = $match.Groups[0].Value.ToLowerInvariant()
            if ($tok -eq 'a.') { $tok = 'adj.' } elseif ($tok -eq 'ad.') { $tok = 'adv.' }
            if (-not $posList.Contains($tok)) { $posList += $tok }
        }
        $meaning = [regex]::Replace($joined, '\b(a|ad|n|v|vt|vi|adj|adv|prep|conj|pron|num|art|int|interj|excl|aux)\.', ' ', 'IgnoreCase')
        $meaning = ($meaning -replace '\s+', ' ').Trim().Trim('；', ';', '，', ',', ' ')
        if ($meaning.Length -eq 0) { $meaning = $joined }

        $ex = ''; if ($example) { $ex = ($example -replace '(\w);(\w)', "`$1'`$2").Trim() }
        $synText = ''; if ($synonymMap.ContainsKey($spelling)) { $synText = (@($synonymMap[$spelling].synonyms) -join ' / ') }

        $rootWords.Add([ordered]@{
            spelling = $spelling
            phoneticUk = $phonetic
            phoneticUs = $phonetic
            partOfSpeech = ($posList -join '/')
            meaningCn = $meaning
            exampleEn = $ex
            exampleCn = ''
            mnemonic = ''
            collocation = ''
            synonyms = $synText
            difficulty = (Get-Difficulty $spelling)
            tags = '雅思,词根联想,乱序便携版'
        })
    }
}
Write-Host ("  词根联想 words: {0}" -f $rootWords.Count)
Write-SeedJson (Join-Path $seedDir '02-ielts-root.json') ([ordered]@{
    id = 'book_ielts_root'; slug = 'ielts-root'; title = '雅思词根+联想（乱序便携版）'
    description = '新东方《雅思词汇词根+联想记忆法》乱序便携版，覆盖雅思高频核心词，配音标、词性与例句，适合通勤与碎片时间快速过词。'
    level = '雅思核心'; tags = '雅思,词根联想,乱序'; words = $rootWords
})

# ---------- 3. 剑桥商务英语 BEC 词汇 ----------
Write-Host 'Parsing BEC 商务英语词汇 ...'
$becPath = Get-Cached 'https://raw.githubusercontent.com/FoyFan/BECVocab/main/Sources/BECVocab/Resources/bec_data.json' 'bec_data.json'
$becData = (Get-Content $becPath -Raw -Encoding UTF8) | ConvertFrom-Json

$becGroups = @{}
foreach ($item in $becData) {
    $spelling = ([string]$item.en).Trim()
    if ($spelling -notmatch "^[A-Za-z][A-Za-z\-' ./&]{0,45}$") { continue }
    $key = $spelling.ToLowerInvariant()
    if (-not $becGroups.ContainsKey($key)) { $becGroups[$key] = [System.Collections.Generic.List[object]]::new() }
    $becGroups[$key].Add($item)
}
$becWords = [System.Collections.Generic.List[object]]::new()
foreach ($key in ($becGroups.Keys | Sort-Object)) {
    $items = $becGroups[$key]
    $spelling = ([string]$items[0].en).Trim()
    $zhParts = @()
    foreach ($it in $items) {
        foreach ($part in ([string]$it.zh -split '[;；]')) {
            $p = $part.Trim()
            if ($p.Length -gt 0 -and ($zhParts -notcontains $p)) { $zhParts += $p }
        }
    }
    $meaning = ($zhParts -join '；')
    $withExample = $items | Where-Object { -not [string]::IsNullOrWhiteSpace([string]$_.ex) } | Select-Object -First 1
    $exampleEn = ''; $exampleCn = ''
    if ($withExample) { $exampleEn = ([string]$withExample.ex).Trim(); $exampleCn = ([string]$withExample.exZh).Trim() }
    $uk = ''; $us = ''
    foreach ($it in $items) {
        if (-not $uk -and $it.uk) { $uk = Clean-Phonetic ([string]$it.uk) }
        if (-not $us -and $it.ipa) { $us = Clean-Phonetic ([string]$it.ipa) }
    }
    $posList = @()
    foreach ($match in [regex]::Matches($meaning, $posPattern, 'IgnoreCase')) {
        $tok = $match.Groups[0].Value.ToLowerInvariant()
        if (-not $posList.Contains($tok)) { $posList += $tok }
    }
    if ($posList.Count -gt 0) {
        $meaning = ([regex]::Replace($meaning, $posPattern, ' ', 'IgnoreCase') -replace '\s+', ' ').Trim().Trim('；', ';', ' ')
    }
    $synText = ''; if ($synonymMap.ContainsKey($spelling)) { $synText = (@($synonymMap[$spelling].synonyms) -join ' / ') }
    $becWords.Add([ordered]@{
        spelling = $spelling
        phoneticUk = $uk
        phoneticUs = $us
        partOfSpeech = ($posList -join '/')
        meaningCn = $meaning
        exampleEn = $exampleEn
        exampleCn = $exampleCn
        mnemonic = ''
        collocation = ''
        synonyms = $synText
        difficulty = (Get-Difficulty $spelling)
        tags = '商务,BEC,职场'
    })
}
Write-Host ("  BEC words: {0}" -f $becWords.Count)
Write-SeedJson (Join-Path $seedDir '03-bec-business.json') ([ordered]@{
    id = 'book_bec_business'; slug = 'bec-business'; title = '剑桥商务英语 BEC 词汇'
    description = '剑桥商务英语（BEC）核心词汇，覆盖会议沟通、商务邮件、谈判汇报、财务与人力资源等办公场景，配英美音标与双语例句。'
    level = '商务英语'; tags = '商务,BEC,职场,办公'; words = $becWords
})

# ---------- 4. 雅思阅读考点词 538 ----------
Write-Host 'Writing 雅思阅读考点词 538 ...'
$seen538 = @{}; $book538 = [System.Collections.Generic.List[object]]::new()
foreach ($e in $reading538) {
    $k = ([string]$e.spelling).ToLowerInvariant()
    if ($seen538.ContainsKey($k)) { continue }
    $seen538[$k] = $true; $book538.Add($e)
}
Write-SeedJson (Join-Path $seedDir '04-ielts-reading-538.json') ([ordered]@{
    id = 'book_ielts_reading_538'; slug = 'ielts-reading-538'; title = '雅思阅读考点词 538'
    description = '刘洪波《雅思阅读考点词真经》538 词，按考点频率分 3 类，重点训练雅思阅读同义替换与定位能力。'
    level = '雅思阅读'; tags = '雅思,阅读,同义替换,考点词'; words = $book538
})

# ---------- 5. 雅思听力同义替换 179 ----------
Write-Host 'Writing 雅思听力同义替换 179 ...'
$seen179 = @{}; $book179 = [System.Collections.Generic.List[object]]::new()
foreach ($e in $listening179) {
    $k = ([string]$e.spelling).ToLowerInvariant()
    if ($seen179.ContainsKey($k)) { continue }
    $seen179[$k] = $true; $book179.Add($e)
}
Write-SeedJson (Join-Path $seedDir '05-ielts-listening-179.json') ([ordered]@{
    id = 'book_ielts_listening_179'; slug = 'ielts-listening-179'; title = '雅思听力同义替换 179'
    description = '雅思听力高频同义替换 179 组，覆盖 Section 1–4 常见改写，训练「听到的不是原词」这一核心失分点。'
    level = '雅思听力'; tags = '雅思,听力,同义替换'; words = $book179
})

# ---------- 同义替换训练库 ----------
$synList = [System.Collections.Generic.List[object]]::new()
foreach ($key in ($synonymMap.Keys | Sort-Object)) {
    $item = $synonymMap[$key]
    $synList.Add([ordered]@{
        word = $item.word; partOfSpeech = $item.partOfSpeech; meaningCn = $item.meaningCn
        synonyms = @($item.synonyms); source = $item.source
    })
}
$synPath = Join-Path $synonymDir 'ielts-synonyms.json'
[System.IO.File]::WriteAllText($synPath, ($synList | ConvertTo-Json -Depth 6 -Compress), (New-Object System.Text.UTF8Encoding($false)))
Write-Host ("  -> ielts-synonyms.json ({0:N0} bytes, {1} entries)" -f (Get-Item $synPath).Length, $synList.Count)
Write-Host 'Done.'

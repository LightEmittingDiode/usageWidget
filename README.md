# Codex Usage Widget

Codex(ChatGPT)와 Claude의 5시간·주간 남은 사용량과 초기화 시각을 한 화면에 상시 표시하는 Windows 위젯입니다.

## Salary

**설정 > 급여**(Configure > Salary)에서 급여 표시를 켜고 급여 단위와 세전 금액을 입력합니다. 새 설치의 기본 입력값은 세전 월 4,294,000원이며 급여 표시는 꺼져 있습니다. 기존에 저장한 급여 설정은 유지됩니다.

- **세후로 표시**(Show net pay)를 켜면 **공제율 (%)**(Tax rate)에 전체 공제율을 직접 입력할 수 있습니다. 0~100 사이에서 소수점 두 자리까지 입력하세요. 월급 3,000,000원에 12.5를 입력하면 월 2,625,000원을 기준으로 누적됩니다. 체크를 해제하면 세전 금액이 표시됩니다.
- 급여를 입력하면 본인 포함 가족 1명, 비과세 급여 0원, 4대 보험 가입, 원천징수 100%를 가정해 예상 공제율을 계산합니다. **Detail…**에서 가족 수와 월 비과세액을 조정하면 월 예상 실수령액과 공제 항목을 확인할 수 있습니다. 공제율을 직접 수정할 수도 있습니다.
- 예상액은 원천징수 기준이며 연말정산 확정 금액과 다를 수 있습니다. 공제 계산에 사용하는 요율과 상·하한, 간이세액표는 `payroll` 폴더에 포함됩니다. 확인된 마지막 값을 잠정 적용하는 기간에는 상세 화면에 안내합니다. 배포 시 실행 파일 옆에 이 폴더를 함께 두세요. 법령 변경을 자동으로 내려받지 않으므로 자료를 갱신해야 합니다.
- **누적 기준**은 연초부터, 월초부터(매달 1일 0시부터), 주초부터(매주 월요일 0시부터), 출근 시부터, 직접 지정 중 선택합니다. 출근 시부터는 출근 전과 휴무일에 0원으로 표시됩니다.
- 연봉은 입력액, 월급은 12배, 일급은 해당 연도 예정 근무일 수, 시급은 해당 연도 점심을 뺀 예정 근무시간을 곱해 연간 금액을 계산합니다. 근무 시간 탭에 없는 공휴일·휴가는 자동으로 빼지 않습니다. 누적은 근무 시간 탭에서 체크한 근무일의 근무 시간에만(점심 제외, 노란 선과 같은 기준) 진행됩니다. 연간 금액을 해당 연도의 예정 근무 초 수로 나눠 쌓으므로, 시급은 일한 1시간마다 시급만큼 늘어납니다.
- 누적액은 저장된 기록 없이 항상 현재 급여와 근무표로 다시 계산합니다. 예: 주초부터, 화·목·금 근무, 목요일 12시라면 화요일 근무 시간 전체와 목요일 출근부터 점심 시작 전까지를 더합니다. 급여나 근무표를 바꾸면 누적 시작 시점부터 새 값으로 계산됩니다. 세전·세후 누적 기록과 설정은 Windows 사용자별 DPAPI로 보호됩니다.

**설정 > 화면 설정**(Configure > Appearance)에서 전체 보기에 표시할 항목을 고릅니다: Codex·Claude 각각의 표시 여부와 5시간·주간 줄, 흰 선(초기화까지 남은 시간)·노란 선(남은 근무시간), 오른쪽 열의 남은 시간·초기화 시각. 숨긴 줄만큼 위젯 높이가 줄어듭니다. 표시 언어는 같은 탭 맨 아래에 있습니다.

**설정 > 알림**(Configure > Alert)에서 알림을 최대 2개까지 켤 수 있습니다. 표시 중인 Codex·Claude의 5시간·주간 남은 사용량이 설정한 % 이하로 떨어지면 Windows 알림을 띄웁니다. 같은 기준으로는 그 창이 초기화될 때까지 한 번만 알리며, 위젯을 다시 실행하면 이미 기준 아래인 항목을 한 번 더 알릴 수 있습니다. **알림 미리 보기**로 알림 모양을 확인할 수 있습니다.

## 실행

먼저 [Windows 위젯 다운로드](downloads/usageWidget-windows.zip)를 받고 압축을 푼 뒤 `CodexUsageWidget.exe`를 더블클릭하세요. 소스에서 빌드하려면 `Build.ps1`을 실행하세요. 우측 상단 `×`는 창만 숨기며, 다시 열거나 완전히 종료하려면 시스템 트레이의 아이콘을 사용하세요. 앱 아이콘은 `app.ico`(어두운 바탕에 Codex·Claude 사용량 막대와 노란·흰 선)이며, `Build.ps1`이 실행 파일에 넣고 위젯은 트레이·설정 창에 표시합니다.

- 매분 `00초`·`20초`·`40초`에 자동 갱신(Codex 조회 + Claude 파일 다시 읽기)
- `↻` 클릭 시 즉시 갱신(Claude도 바로 조회)
- Claude는 매분 `00초`에 자동 조회(요청에 약 4초가 걸려 화면 값은 `04초` 전후에 바뀜, 아래 "Claude 사용량 연동" 참고)
- 제목 부분을 드래그해 위치 이동
- API 키 불필요: 현재 Codex 로그인 사용
- `HH:mm:ss` 현재 시각과 영문 월·날짜 표시
- 시계 옆 오른쪽 위에 `⏱`(설정)·`↻`(갱신)·`×`(숨기기) 버튼을 한 줄로 배치
- 날짜·근무 퍼센트·퇴근 잔여시간을 시계 아래 한 줄(`Dec 03 · 54.80% · 4h 03m left`)로 표시
- **Configure > Appearance** 맨 아래에서 한국어 또는 English를 선택하고 Save를 누르면 위젯과 설정, 트레이 메뉴에 바로 적용됩니다. 기본 언어는 영어입니다. 한국어 화면에서는 **설정 > 화면 설정**에서 변경 후 저장하세요. 한국어 화면에서는 숫자 뒤의 단위(월·일·시간·분)를 70% 크기로 작게 표시합니다(행 이름인 5시간·주간은 제외).
- **Configure > Theme**(한국어: **설정 > 테마**)에서 Font를 고르고 미리보기를 확인한 뒤 Save를 누릅니다. 저장한 글꼴은 다음 실행에도 그대로 유지됩니다. 새 설치와 **Restore Defaults**의 기본 글꼴은 동봉된 Pretendard GOV(Light·Regular)이며, 한글이 들어 있어 한국어와 English 화면 모두 같은 글꼴로 표시합니다. Saira Condensed와 Noto Sans를 포함한 다른 글꼴도 선택할 수 있습니다(Saira Condensed·Noto Sans에는 한글이 없어 한국어 화면의 작은 글자는 맑은 고딕으로 표시). 이 버전을 처음 실행하면 기존 설정도 한 번만 Pretendard GOV로 바뀌고(설정 파일에 표시를 남김), 그 뒤에 고른 글꼴은 바뀌지 않습니다. 실행 파일과 함께 `fonts` 폴더를 유지하세요.
- **Restore Defaults**를 누르면 글꼴과 세 가지 색상이 함께 초기화됩니다. 색상은 유지하고 글꼴만 바꾸려면 Font에서 직접 선택하세요.
- 글자는 ClearType(격자 맞춤)으로 그려 얇은 글꼴도 또렷하게 표시. 비교용으로 `CODEX_USAGE_WIDGET_TEXT_HINT`=`aa`(기존 회색조) / `gridfit` / `cleartype` 지정 가능
  - 동봉된 Saira Condensed는 SIL Open Font License 1.1로 제공되며 `fonts/SairaCondensed-LICENSE.txt`에 저작권과 라이선스가 포함되어 있습니다.
  - 동봉된 Pretendard GOV는 SIL Open Font License 1.1로 제공되며 `fonts/PretendardGOV-LICENSE.txt`에 저작권과 라이선스가 포함되어 있습니다.
- 항상 1.5배 크기로 시작하고, 더블클릭하면 1.5배 → 2배 → 1배 → 1.5배 순서로 크기를 전환
- 남은 사용량이 내려가면 숫자가 빨간색으로 바뀐 뒤 15초 동안 흰색으로 복귀
- 시계 숫자가 바뀔 때 기존 글꼴을 유지한 플랩 전환 효과 표시
- 근무 진행률과 퇴근까지 남은 시간은 값이 달라진 숫자만 플랩 전환
- 5시간 노란 막대는 해당 5시간 창 안의 실제 근무 가능 시간을 기준으로 100%에서 시작해 감소
- 5시간 노란 막대 계산에서는 설정한 점심시간을 근로시간에서 제외
- 주간 노란 막대는 `초기화까지 남은 예정 근로시간 ÷ 주간 총 근로시간`을 표시
- 주간 노란 막대도 설정한 점심시간을 남은 근로시간과 주간 총 근로시간 양쪽에서 제외(근무시간이 모두 남아 있으면 100%)
- 하루 근무 진행 막대에 점심 시작·종료 시각을 흰색 세로선으로 표시
- 근무시간 안의 초기화 시각은 세로선으로 표시: 5시간은 서비스 색(Codex 파란색·Claude 주황색), 주간은 서비스 색이 약간 섞인 회청색(각 사용량 막대와 같은 색)
- ALL 화면의 남은 % 숫자는 오른쪽 정렬해 % 기호가 한 줄로 맞춰짐
- ALL 화면에서도 막대 아래에 흰 마커(창의 남은 시간)·노란 마커(남은 근무시간)의 % 값을 표시(가까우면 겹치지 않게 좌우로 벌림)
- 근무 설정 기본값(새 설치): 월요일~금요일 09:00~18:00, 점심 12:00~13:00

## 화면 전환: ALL · CODEX · CLAUDE

근무 막대 아래의 탭을 클릭해 전환합니다(트레이 메뉴의 `Show …` 항목도 같음). 선택한 화면은 다른 설정과 함께 저장됩니다.

- **ALL**(기본): Codex와 Claude를 구분선으로 나눈 표 두 개로 동시에 표시합니다. 각 줄의 열은 `5H`/`WK` | 남은 비율(오른쪽 정렬) | 사용량 막대(흰색 = 창의 남은 시간, 노란색 = 남은 근무시간 마커, 마커 아래 % 숫자) | 남은 시간(위)·초기화 시각(아래)입니다.
- **CODEX** / **CLAUDE**: 기존 큰 카드 두 장(마커 % 숫자 포함)으로 한 서비스만 표시합니다.
- 탭 줄이나 ALL 화면의 구역 제목 위에 마우스를 올리면 상세 정보가 나옵니다. Claude는 창별로 **Claude Code가 값을 실제로 전달한 시각**, **Status Line이 마지막으로 실행된 시각**, **위젯이 파일을 마지막으로 읽은 시각**을 따로 보여 줍니다.
- 구역 제목 오른쪽 시각은 두 서비스 모두 `HH:mm:ss` 형식입니다. Codex는 마지막으로 조회에 성공한 시각, Claude는 마지막으로 새 수치를 받은 시각(위젯이 파일을 읽은 시각이 아님)입니다.

## Claude 사용량 연동

Claude 사용량은 두 경로로 받습니다. 로그인 토큰은 읽지 않습니다.

1. **매분 00초 자동 조회(+ `↻`/Refresh Now 수동 조회):** 위젯이 `claude -p`로 아주 작은 요청을 보냅니다(Haiku, 도구·MCP 없음, 세션 저장 안 함, 1회 약 1k 토큰·약 4초). 응답 스트림의 `rate_limit_event`에 들어 있는 5시간·주간 사용률을 `ClaudeStatusBridge.exe`에 넘겨 기록합니다. Claude Code CLI(`%USERPROFILE%\.local\bin\claude.exe` 또는 PATH)가 필요하며, 이 요청 자체도 사용량에 아주 조금 포함됩니다. 작업 폴더는 `%LOCALAPPDATA%\CodexUsageWidget\claude-poll`입니다.
2. **Status Line:** [Claude Code Status Line](https://code.claude.com/docs/en/statusline#rate-limit-usage)이 전달하는 JSON의 `rate_limits.five_hour`·`rate_limits.seven_day`(`used_percentage`, `resets_at`). CLI로 작업 중일 때 응답마다 들어옵니다.

조회 상태(마지막 성공 시각, 실패 이유)는 CLAUDE 구역 제목에 마우스를 올리면 보입니다.

```
Claude Code ──stdin JSON──▶ ClaudeStatusBridge.exe ──▶ %LOCALAPPDATA%\CodexUsageWidget\claude-usage.json ──▶ 위젯(20초마다 읽기)
                                   └─▶ 기존 Status Line 명령(있으면 그대로 실행해 화면 유지)
```

### 설정

1. `Build.ps1`을 실행해 `CodexUsageWidget.exe`와 `ClaudeStatusBridge.exe`를 빌드합니다(실행 중인 위젯은 먼저 종료).
2. `Setup-ClaudeStatusLine.ps1`을 우클릭 → **PowerShell에서 실행**합니다.
   - `ClaudeStatusBridge.exe`를 `%USERPROFILE%\.claude\codex-usage-widget`에 복사하고, `%USERPROFILE%\.claude\settings.json`의 `statusLine.command`를 그 경로로 바꿉니다. 바꾸기 전 `settings.json`은 `settings.json.before-codex-usage-widget-<시각>.bak`으로 백업합니다(파일이 없었으면 새로 만들고 백업은 없습니다).
   - 이미 커스텀 Status Line이 있으면 그 명령을 `statusline-chain.json`에 저장하고, 브리지가 값을 기록한 뒤 같은 입력으로 그 명령을 실행해 출력을 그대로 보여 줍니다. `padding`·`refreshInterval`은 유지됩니다.
   - 기존 Status Line이 없으면 `[Opus] 5h 76.5% left · 7d 58.8% left` 같은 짧은 줄을 표시합니다.
3. 터미널에서 Claude Code CLI(`claude`)로 메시지를 한 번 보내면 첫 응답 뒤부터 값이 들어옵니다.
   - Claude 데스크톱 앱의 Code 탭은 Status Line을 실행하지 않으므로, 앱에서만 작업하면 값이 마지막으로 받은 상태에서 멈춥니다.
   - CLI 설치: `irm https://claude.ai/install.ps1 | iex` (설치 위치 `%USERPROFILE%\.local\bin`이 PATH에 있어야 함)

자동 검증(빌드 + 샘플 JSON): `powershell -NoProfile -ExecutionPolicy Bypass -File .\Test-ClaudeIntegration.ps1`  
Claude Code에 마무리를 맡길 때는 `HANDOFF-ClaudeCode.md`를 읽게 하세요.

상태 확인: `.\Setup-ClaudeStatusLine.ps1 -Status` · 원래대로 되돌리기: `.\Setup-ClaudeStatusLine.ps1 -Uninstall`
브리지를 다시 빌드했다면 설치 경로로 복사되도록 `Setup-ClaudeStatusLine.ps1`을 다시 실행하세요.

참고
- 기존 명령은 Claude Code와 같은 셸로 실행합니다(Git Bash에서 시작되면 Git Bash, 아니면 PowerShell). 필요하면 `-Shell bash` 또는 `-Shell powershell`로 지정하세요.
- 프로젝트의 `.claude/settings.json`이나 `settings.local.json`에 별도 `statusLine`이 있으면 그 프로젝트에서는 그것이 우선합니다.
- Claude의 `rate_limits`는 claude.ai 구독 계정(Pro·Max, 이 PC에서는 Team 계정에서도 확인됨)에서만, 세션의 첫 API 응답 뒤에 전달됩니다.

### 저장 파일 `claude-usage.json`

창별로 `used_percentage`, `resets_at`, `received_at`(Claude Code가 그 값을 전달한 시각)과 `statusline_seen_at`(Status Line 마지막 실행 시각)만 저장합니다. 여러 세션이 동시에 기록해도 되도록 잠금 후 원자적으로 교체합니다. `sessions`에는 세션 ID의 짧은 해시와 마지막 값만 둡니다. 멈춰 있던 세션이 Status Line을 다시 실행하면서 오래된 값을 보내도, 그 세션 기준으로 바뀐 값이 아니면 다른 세션이 보낸 최신 값을 덮어쓰지 않게 하기 위한 것입니다.

### 값이 없거나 초기화 시각이 지났을 때

- 값을 받은 지 30분이 지났으면(자동 조회가 계속 실패하고 CLI 응답도 없음) 숫자는 회색, 막대는 흐린 색으로 바꾸고 구역 제목 옆에 주황색 `stale · 12:49:07`을 표시합니다. 공간이 부족하면 `stale · 12:49` → `stale` 순으로 줄입니다.
- 첫 응답 전이거나 한쪽 창만 전달된 경우: 없는 값은 `—`와 `no data yet`으로 표시합니다.
- 초기화 시각이 지났는데 새 값이 아직 없으면 사용률을 0%로 가정하지 않습니다. `—`와 `reset · awaiting`으로 표시하고, 막대·노란 마커·근무 막대의 초기화 선은 그리지 않습니다. 마지막 값은 상세 정보에서만 보입니다.

## Windows 시작 시 자동 실행

`Install-Startup.ps1`을 우클릭한 뒤 **PowerShell에서 실행**하세요. 제거하려면 Windows의 시작프로그램 폴더에서 `Codex Usage Widget` 바로가기를 삭제하면 됩니다.

## 참고

Codex 값은 로컬 Codex app-server의 읽기 전용 사용량 메서드를 사용합니다. 해당 인터페이스는 실험적이므로 Codex 업데이트 후 동작이 바뀔 수 있습니다.

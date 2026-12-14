# Mote 서버

.NET 10 SDK가 설치된 개발 PC에서 프로젝트 루트 기준으로 실행합니다. Git에 남기는 `appsettings.Development.json`은 빈 값으로 된 설정 목록입니다. 실행 시 이 파일을 읽지 않습니다. 개발용 값은 .NET 사용자 비밀이나 환경 변수에 저장합니다. 로컬 Google 콜백은 `https://localhost:7248/api/auth/google/callback`을 사용합니다.

```powershell
dotnet dev-certs https --trust
dotnet run --project Server/Mote.Server.csproj
```

Unity 클라이언트의 접속 주소는 `Assets/Resources/ServerSettings.asset`의 **Server Url**에서 설정합니다. 에디터에서 이 값이 비어 있으면 같은 에셋의 **Editor Fallback Url**을 사용합니다.

Google OIDC, GPGS, 게스트 및 세션 복원은 UGS 인증 후 동일하게 `POST /api/auth/login`을 호출합니다. 본문은 비워 두고 `Authorization: Bearer <UGS AccessToken>` 헤더를 보냅니다. 서버는 Unity 공개 키로 서명과 발급자를 확인하고 토큰 유효 기간, 프로젝트 ID와 audience를 검증합니다. 성공 응답은 `200 {"playerId":"..."}`, 인증 실패는 `401`입니다.

행성 배치와 방명록은 Neon PostgreSQL의 `mote` 스키마에 저장합니다. 로컬 개발에서는 .NET 사용자 비밀의 `ConnectionStrings:Planets`, 배포 환경에서는 `ConnectionStrings__Planets`에 Npgsql 연결 문자열을 설정합니다. Neon의 풀링 호스트와 `SSL Mode=VerifyFull;Channel Binding=Require`를 사용합니다. 첫 실행 시 서버가 테이블을 생성합니다.

## PC Google 로그인

Google Cloud의 기존 웹 OAuth 클라이언트에 개발용 리디렉션 URI `https://localhost:7248/api/auth/google/callback`과 운영용 리디렉션 URI `https://server-mote.openfr.kr/api/auth/google/callback`을 등록합니다. 개발 서버는 .NET 사용자 비밀 저장소의 `Google:ClientSecret`을 읽습니다.

Google 버튼을 누르면 기본 브라우저에서 계정을 선택합니다. 서버는 브라우저를 게임의 임시 루프백 포트로 돌려보내고, 게임은 PKCE로 발급 코드를 교환한 뒤 Android와 같은 UGS 공급자로 로그인합니다.

## 운영 서버

`Production` 설정은 서비스 프로세스의 환경 변수에서만 읽습니다. 게시물에는 appsettings 파일이 포함되지 않습니다. Caddy가 HTTPS를 처리하고 Kestrel의 루프백 주소로 요청을 전달합니다. 운영 설정 파일은 배포 디렉터리 밖의 `/etc/openframe-deploy/mote.env`에 root 소유 및 권한 0600으로 보관합니다.

| 운영 변수 | 채울 값 |
| --- | --- |
| `Urls` | `http://127.0.0.1:5248` |
| `AllowedHosts` | `server-mote.openfr.kr` |
| `Unity__ProjectId` | 기존 Unity 프로젝트 ID |
| `ConnectionStrings__Planets` | 기존 Neon 연결 문자열 |
| `Google__ClientId`, `Google__ClientSecret` | 기존 Google 웹 OAuth 클라이언트 ID와 비밀키 |
| `Google__RedirectUri` | `https://server-mote.openfr.kr/api/auth/google/callback` |
| `Shop__Decorations__<상품ID>__Kind` | Google Play 상품 ID에 대응하는 신규 장식 `kind`입니다. 기존 무료 장식 ID는 사용할 수 없습니다. |
| `SocialEncryption__ActiveKey`, `SocialEncryption__Keys__1` | 사용 중인 키 번호와 실제 키. 과거 키가 있으면 해당 번호도 모두 유지 |
| `Logging__LogLevel__Default` | 기본 로그 수준. 예: `Information` |

첫 전환에서는 기존 서비스와 같은 값을 환경 파일에 옮긴 뒤 새 버전을 배포합니다. 서비스 재시작 후 공개 주소의 `POST /api/auth/login`이 인증 없이 `401`을 반환하는지 확인하고, 실제 로그인과 기존 메시지 조회까지 확인합니다. 기존 JSON에 담긴 비밀과 환경 파일의 복구 사본은 권한이 제한된 비밀 저장소에 보관합니다. 빈 Git 템플릿으로는 실제 비밀값을 복원할 수 없습니다.

### 유료 꾸미기 상품

Google Play의 일회성 상품 ID를 `PlanetShopCatalog`에 `NonConsumable`로 추가합니다. 지급할 장식은 같은 `kind`로 `PlanetDecorationCatalog`에 추가하고 `Requires Purchase`를 활성화합니다. 서버에서 상품 ID와 장식 `kind`를 연결합니다.

### 상점 상품 노출 변경

Google Play Console의 **수익 창출 → 제품 → 일회성 제품 → 구매 옵션 및 혜택**에서 구입 옵션을 활성화하거나 비활성화합니다. 서버는 Play Developer API의 `oneTimeProducts.list`에서 활성 구입 옵션을 확인하고, 앱은 기기에서 구매 가능한 상품만 표시합니다. Play Billing 서비스 계정에 해당 앱의 일회성 제품 조회 권한이 필요합니다.

앱은 상점을 열 때와 열린 동안 10초마다 확인하며, 서버의 상품 상태 캐시는 15초입니다. Play API에서 변경된 상태를 반환하면 서버 재시작이나 앱 업데이트 없이 반영됩니다. 구매 복구와 이미 시작된 결제를 처리할 수 있도록 상품 ID와 지급 대상의 연결은 보존합니다.

서버는 구매 처리와 함께 확인 작업을 저장합니다. 클라이언트가 Play 구매를 확인하지 못하면 서버가 소비 또는 확인을 재시도합니다. 대기 중인 구매 토큰은 소셜 키링으로 암호화하며, 확인이나 취소가 확인되면 토큰을 지웁니다. Play 서비스 계정에 상품 조회, 소비, 구매 확인 및 무효화 주문 조회 권한이 필요합니다. Ubuntu에서는 이 서비스 계정의 인증 파일을 `GOOGLE_APPLICATION_CREDENTIALS`에 지정합니다.

푸시와 구매 확인 워커는 시작 시 미처리 작업을 읽고, 이후 새 작업 신호 또는 DB에 기록된 다음 처리 시각까지 대기합니다. 구매 확인은 클라이언트가 먼저 처리할 수 있도록 지급 2분 뒤에 시작합니다. 신호는 같은 서버 프로세스에만 전달됩니다. 신호 누락이나 다른 인스턴스의 종료에 대비해 대기할 작업이 없어도 6시간마다 다시 확인합니다.

취소되지 않은 구매가 있으면 서버는 Play 무효화 주문을 15분마다 조회합니다. 마지막 성공 시각은 메모리에서 갱신하고 첫 성공 시점과 이후 6시간마다 DB에 저장합니다. 재시작하면 저장된 시각보다 1시간 앞선 시점부터 다시 조회합니다. 장식과 광고 제거권의 환불을 처리하며 광고 제거권은 유효한 수량으로 기간을 다시 계산합니다. 기존 광고 제거권에 지급 시각과 수량이 없으면 연속된 만료일 간격을 이용해 추정합니다. Play 조회 범위보다 오래 작업이 중단되면 로그에 경고를 남깁니다. 해당 기간의 주문은 Play Console 기록과 대조해 처리해야 합니다.

## 탈퇴와 신고

탈퇴가 진행되면 해당 계정의 새 데이터 쓰기를 중지하고 로컬 DB를 지웁니다. Unity Friends 또는 Unity Authentication 정리에 실패하면 후속 탈퇴나 로그인 요청에서 외부 정리를 다시 시도합니다. 이미 탈퇴한 계정의 잔존 데이터를 기존 DB에서 정리해야 한다면 백업을 확보하고 새 서버에서 `dotnet Mote.Server.dll --repair-withdrawn-data`를 한 번 실행합니다.

앱 내 신고는 선택한 사유와 함께 `mote.moderation_reports`에 기록합니다. 신고 본문 사본은 암호화하며, 기존 메시지나 방명록을 지워도 검토 기록을 보존합니다. 제한된 운영 셸에서 `dotnet Mote.Server.dll --moderation-list`로 대기 신고와 사유를 확인하고, `--moderation-read <id>`로 신고 내용을 읽습니다. 기존 앱에서 사유 없이 접수한 신고는 `reason: null`로 표시합니다. 신고를 접수하면 대기 목록에 올라갑니다. 검토 결과는 `--moderation-resolve <id> dismissed` 또는 `--moderation-resolve <id> actioned`로 기록합니다. `actioned`는 운영자가 이미 조치했다는 기록입니다. 관련 계정이 탈퇴하면 연결된 신고 기록도 DB에서 삭제됩니다.

## 소셜 데이터 암호화

서버 비밀 저장소에 `SocialEncryption__ActiveKey=1`과 `SocialEncryption__Keys__1`을 설정합니다. 키 값은 암호학적 난수 32바이트를 Base64로 인코딩한 문자열입니다. 같은 DB를 사용하는 모든 인스턴스는 같은 키 목록을 사용합니다. 키는 배포 파일, Unity 에셋, DB와 분리해 보관하고 복구용 사본을 비밀 저장소에 백업합니다. 로컬 사용자 비밀에서는 구분자로 `:`를 사용합니다.

기존 데이터가 있다면 먼저 DB 백업과 키 복구 가능 여부를 확인하고 구버전 서비스를 중지합니다. 새 릴리스 디렉터리에서 서비스 계정과 같은 환경으로 아래 명령을 한 번 실행합니다.

```sh
dotnet Mote.Server.dll --migrate-social-storage
```

명령이 성공하면 새 서버를 시작합니다. DM과 방명록 본문은 인증된 암호문으로 이관되며 기존 평문 열은 비웁니다. 구버전으로 복귀하려면 이관 전 DB 백업도 필요합니다. 과거 백업 및 Neon 복구 이력은 보존 기간 동안 별도로 보호합니다. 키를 교체할 때는 새 번호에 새 키를 추가하고 ActiveKey를 전환합니다. 과거 기록 복호화를 위해 이전 번호와 키도 보관합니다.

업데이트된 클라이언트는 인증된 HTTPS 로그인에서 계정별 캐시 키를 받아 메모리에 보관합니다. 구버전 서버에서 키를 받지 못하면 세션 메모리 캐시만 사용합니다. 친구 관계는 UGS Friends에서 조회하며, 서버는 친구가 아닌 상대와 차단된 상대의 DM 미리보기를 제외합니다. 참여자 ID, 시각, 검색 가능한 공개 프로필과 행성 배치는 본문 암호화 범위 밖입니다.

## Windows 배포 앱

바탕화면의 **OpenFrame Deploy** 바로가기로 실행합니다. 앱 소스는 바탕화면의 `Tools/ServerDeploy`에 있으며, 해당 폴더에서 `.\package.ps1`을 실행하면 `dist/OpenFrame Deploy`에 다시 빌드됩니다.

1. **Mote → 연결 확인**으로 SSH 접속을 확인합니다. **자동 시작 설정**은 Ubuntu 계정당 최초 한 번 실행합니다. 별도 SSH 창에서 sudo 인증을 마치면 로그아웃 후에도 서비스가 유지됩니다.
2. **환경 변수** 창은 저장할 때 파일 전체를 교체합니다. 위 표의 설정을 한 줄에 하나씩 입력합니다. 기존 키를 교체할 때도 사용 중인 나머지 설정을 함께 보존합니다.
3. **빌드 및 배포**를 누르면 Linux 빌드, 업로드, 서비스 재시작, 인증 API의 401 응답 확인 순으로 진행합니다. 재시작하는 동안 잠시 접속이 끊길 수 있습니다. 새 버전이 정상 응답을 주지 않으면 기존 릴리스가 있는 경우 직전 버전으로 복귀합니다. 데이터베이스 변경은 이 복귀 범위에 포함되지 않습니다.

**서버 추가**로 SSH 대상과 서비스 이름을 지정할 수 있습니다. .NET은 csproj를 선택하고, 다른 런타임은 실행 파일 또는 실행 스크립트가 들어 있는 Linux 게시 폴더를 선택합니다. 스크립트에 필요한 런타임은 대상 Ubuntu에 설치되어 있어야 합니다. 상태 확인 요청은 서버 내부 127.0.0.1로 보냅니다. 기존 서비스가 포트를 사용 중이면 첫 배포는 중단되므로, 기존 서비스를 이전할 때에는 최초 전환 시간을 지정하세요.

## Android 푸시 알림

Firebase 콘솔에서 Mote에 사용하는 Google Cloud 프로젝트를 선택하고 Android 앱 `com.OpenFrame.Mote`를 등록합니다. 다운로드한 `google-services.json`을 Unity 프로젝트 루트의 `Firebase/`에 넣고 앱을 다시 빌드합니다.

Ubuntu에서는 Firebase Cloud Messaging API를 사용할 수 있는 서비스 계정의 인증 파일을 배포 폴더 밖에 두고 서비스 사용자에게 읽기 권한을 줍니다. Deploy의 환경 변수에 `Firebase__ProjectId`로 Firebase 프로젝트 ID를, `GOOGLE_APPLICATION_CREDENTIALS`로 Ubuntu의 인증 파일 절대 경로를 지정한 뒤 서버를 배포합니다.

Android와 iOS 출시 빌드는 각 플랫폼의 Firebase 클라이언트 설정을 요구합니다. Android App Bundle과 출시 APK를 만들 때는 `Firebase/google-services.json`을, 출시 Xcode 프로젝트를 만들 때는 `Firebase/GoogleService-Info.plist`를 사용합니다. 개발 빌드는 이 파일 없이 실행할 수 있습니다.

Google Play 서명 키스토어는 프로젝트 밖에 보관합니다. Unity의 Mote 빌드 도구는 `MOTE_ANDROID_KEYSTORE_PATH` 또는 Windows 사용자 폴더 `%LOCALAPPDATA%/OpenFrame/Mote/Signing`의 키를 사용합니다. CI에서는 `MOTE_ANDROID_KEY_ALIAS`, `MOTE_ANDROID_KEYSTORE_PASSWORD`, `MOTE_ANDROID_KEY_PASSWORD`를 빌드 환경에 주입할 수 있습니다. Git 이력에 이미 들어간 키는 Play Console에서 역할을 확인하고 교체 여부를 결정합니다.

서로 다른 계정 두 개로 로그인하고 수신 기기에서 알림을 허용합니다. 수신 앱을 홈으로 내린 뒤 다른 계정에서 메시지, 친구 요청 또는 방명록을 보내 알림을 확인합니다. 메시지, 친구 요청, 방명록 알림은 기기마다 개별적으로 켜거나 끌 수 있습니다. 메시지 알림은 기본으로 보낸 사람과 본문 미리보기를 표시합니다. 앱의 설정 → 알림에서 두 항목을 각각 끄고 적용하면 해당 기기의 서버 설정이 동기화됩니다. 방명록 알림에는 본문을 포함하지 않습니다.

iPhone도 같은 Firebase 프로젝트에서 번들 ID `com.OpenFrame.Mote`로 등록합니다. `GoogleService-Info.plist`를 프로젝트 루트의 `Firebase/`에 넣고, Firebase 프로젝트 설정의 Cloud Messaging 탭에서 Apple 앱의 APNs 인증 키를 등록합니다. Apple Developer의 해당 App ID에서 Push Notifications를 켭니다. 설정 파일이 있으면 Unity가 Xcode 출력에 Firebase Messaging과 푸시 권한을 추가합니다.

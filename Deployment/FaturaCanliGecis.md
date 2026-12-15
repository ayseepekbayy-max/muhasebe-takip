# Fatura canlı geçişi

Canlı adımlara açık onaydan sonra başlayın. AutoMigrate=false ve Render Auto-Deploy Off kalır. PostgreSQL bağlantılarında mevcut doğrulanmış TLS DNS adını, verify-full ve sistem CA deposunu kullanın. Parolayı psql istemine girin. Geçiş çıktısını özel operasyon kaydında tutun.

## Kod ve yetki kapısı

- Feature çalışma kopyasının tabanını ve güncel origin/main farkını doğrulayın. Değişiklikleri tek PR'da inceleyin, CI sonuçlarını kaydedin ve birleşen commit'i belirleyin. Render sürümü migration sonrası doğrulama tamamlanana kadar 37fe10c olarak kalır.
- Dondurma öncesinde geçici salt okunur rolle privileges-before.postgresql.sql ve FaturaGecisOnKontrolu.postgresql.sql çalıştırın. Yetki kontrolü 0 FAIL, 0 BEKLIYOR ve exit 0 vermeli. Veri bütünlüğü sorgularında yeni bulgu varsa durun. Referans tablosuna DELETE vermeyin.
- FaturaGecisOnKontrolu dosyasını çalıştırırken Deployment ve Tests dizinleri ortak bağlama kökünden görünür olmalı. psql -X ve ON_ERROR_STOP=1 kullanın. Her sorgunun sıfırdan farklı çıkışında durun.

## Yazma dondurma ve yedek

- Bakım yanıtını etkinleştirin, kullanıcı trafiğini kesin, eski web süreçlerini, arka plan yazıcılarını ve zamanlanmış görevleri durdurun. Yalnızca HTTP bakımı arka plan yazmalarını durdurmaz. Açık finansal işlemlerin bitmesini ve veritabanında uygulama yazıcılarının kalmadığını doğrulayın. Bu kapı Render üzerinde doğrulanamıyorsa migration başlatmayın.
- Dondurma sonrası yeni Render export alın. Export kimliği, zaman, son canlı commit ve PITR sınırını kaydedin. Network none ve portsuz yeni izole örneğe geri yükleyin. Dosya varlığı, geri yükleme başarısı, migration geçmişi ve bütünlük kontrollerini doğrulayın. BEFORE/AFTER prova kopyalarını veya önceki yedeği yeniden kullanmayın.
- Yeni izole geri yüklemede before.sql ile karşılaştırma özeti alın. Bakiyeler, sayaçlar, fatura ve belge kayıtları özel izole ortamda kalır.

## Migration komutu

Aşağıdaki komutu Deployment dizini çalışma kopyasının kökünde görünürken çalıştırın. pgHostName değişkeni önceden doğrulanmış TLS ana makine adını içerir. Bu adım yönetici oturumu gerektirir.

~~~powershell
$sqlDir = (Resolve-Path -LiteralPath '.\Deployment').Path
docker run --rm -it -e PGSSLMODE=verify-full -e PGSSLROOTCERT=system --mount "type=bind,source=$sqlDir,target=/deployment,readonly" firmova-psql:18 psql -X -W -v ON_ERROR_STOP=1 -h $pgHostName -d muhasebe_db -U muhasebe_rotation_2026 -f /deployment/FaturaCanliMigration.postgresql.sql
if ($LASTEXITCODE -ne 0) { throw 'Migration sonucu doğrulanana kadar geçiş durduruldu.' }
~~~

Komut iki migration'ı SET LOCAL ROLE muhasebe_db_user altında aynı transaction içinde uygular. Geçmiş 37 kayıttan 39 kayda çıkar. TrackCompanyFiles korunur. Beklenmedik state ve tekrar çalıştırma hata verir. İstemci koparsa tekrar çalıştırmadan önce salt okunur oturumda transaction sonucunu ve geçmişi belirleyin.

## Doğrulama, deploy ve çıkış

- Yazma kapalıyken salt okunur rol ile privileges-after.postgresql.sql ve bütünlük kontrolünü çalıştırın. Canlı migration sonrası export'u ayrı ağsız örneğe yükleyin. Dondurma sonrası BEFORE özetini yeni izole kopyaya aktarın ve after.sql ile 34/34, exit 0 doğrulayın. Canlıda prova amaçlı tablo oluşturmayın. Canlı sonuçlarla izole sonuçları karıştırmayın.
- Yalnızca doğrulanan PR birleşim commit'ini Render'da manuel deploy edin. Genel yazmaları açmadan başlatma loglarını, beklenen commit ve uygulama rolünü, giriş ve fatura liste/detay erişimini kontrol edin. Yetkili ve gerçek veriyi değiştirmeyen kontrollerle kasa, banka ve cari görünümlerini karşılaştırın. Deploy süreçleri arka plan yazarlarını erken başlatabiliyorsa bakım sınırını önceden doğrulayın.
- Yazmaları açtıktan sonra hata ve işlem geçmişini izleyin. Onaylı bir sentetik firma varsa satış/alış ve tahsilat/ödeme denemesini bu firmada yapın. Geçici salt okunur rolün oturum ve bağımlılıklarını kontrol edin. Yetkili yönetici daha sonra yalnızca bu role verilen geçici ACL'leri açıkça kaldırıp rolü düşürsün. DROP OWNED kullanmayın. Geçici export ve teşhis kopyalarını saklama politikasına göre temizleyin.

## Geri dönüş

- Migration commit öncesi hata verdiyse transaction'ın geri alındığını salt okunur geçmiş ve şema sorgularıyla doğrulayın. Başarıyla geri alındıysa eski sürüm aynı veritabanıyla yeniden açılabilir.
- Commit sonrasında eski sürümü tek başına yeniden açmayın. Eski kod yeni kayıt numarası sütunlarını kullanmaz ve eski global benzersizlik indeksi kaldırılmıştır. Yazmalar kapalıyken gerekirse doğrulanmış dondurma yedeğini ayrı bir PostgreSQL örneğine yükleyin, karşılaştırın ve 37fe10c sürümünü bu örneğe yönlendirin. Önceki veritabanını inceleme için koruyun.
- Yazmalar tekrar açıldıysa kör geri yükleme son işlemleri kaybettirir. Önce yazmaları durdurup farkı ölçün, yeni işlemlerin korunma veya taşıma planını onaylatın. Geri dönüş ve yeniden açma ayrı karar kapılarıdır.

-- Bộ dữ liệu local tùy chọn: +10 cơ sở, +50 phòng, +300 khách, +30 hợp đồng, +80 hóa đơn, +30 ticket.
-- Chạy bằng: python database/tools/load_large_demo.py (runner sao lưu, cấp hash và chép PDF thật lên ổ lưu trữ).
-- Không thêm vào init.sql. Không tắt trigger/ràng buộc, không sửa dữ liệu có sẵn, không gọi cổng thanh toán.
-- UUID cố định theo bộ dữ liệu: chạy lại đầy đủ thì bỏ qua; bộ dữ liệu thiếu một phần thì dừng để kiểm tra.
CREATE FUNCTION pg_temp.demo_id(kind text, ordinal integer) RETURNS uuid LANGUAGE sql IMMUTABLE AS $$
 SELECT md5('smartrent-large-demo-v1:'||kind||':'||ordinal)::uuid
$$;

DO $$
DECLARE
 cfg jsonb; actor uuid; attachment uuid:=pg_temp.demo_id('file',1); address jsonb; property uuid; room uuid;
 customer uuid; lease uuid; invoice uuid; period uuid; issue_total numeric; rent numeric; charges jsonb; amenities jsonb;
 i integer; p integer; slot integer; j integer; n integer:=0; before_counts integer[]; first_month date;
 from_day date; to_day date; reading_from timestamptz; reading_to timestamptz; previous_at timestamptz;
 electric numeric; water numeric; electric_use numeric; water_use numeric; end_date date; days_in_month integer; days_used integer;
 lines jsonb; subject text; category text; ticket_status text; opened timestamptz; states text[]:=ARRAY['new','accepted','in_progress','waiting','resolved','closed'];
 surnames text[]:=ARRAY['Nguyễn','Trần','Lê','Phạm','Hoàng','Huỳnh','Phan','Vũ','Võ','Đặng','Bùi','Đỗ','Hồ','Ngô','Dương','Lý','Đinh','Trịnh','Mai','Tạ'];
 middles text[]:=ARRAY['Minh','Thanh','Ngọc','Gia','Hoài']; given_names text[]:=ARRAY['Anh','Linh','Bảo'];
 full_name text; categories text[]:=ARRAY['ELECTRICITY','WATER','INTERNET','OTHER'];
 subjects text[]:=ARRAY['Ổ cắm điện cần kiểm tra','Vòi nước bị rò rỉ','Wi-Fi chậm vào buổi tối','Bản lề cửa cần bảo dưỡng'];
BEGIN
 PERFORM pg_advisory_xact_lock(hashtextextended('smartrent-large-demo-v1',0));
 SELECT payload INTO STRICT cfg FROM demo_seed_config;
 SELECT id INTO actor FROM users WHERE role='admin' AND is_active;
 IF actor IS NULL THEN RAISE EXCEPTION 'Cần có admin đang hoạt động trước khi nạp dữ liệu mẫu.'; END IF;
 SELECT ARRAY[
   (SELECT count(*)::int FROM users WHERE id IN (SELECT pg_temp.demo_id('user',g) FROM generate_series(1,300) g)),
   (SELECT count(*)::int FROM properties WHERE id IN (SELECT pg_temp.demo_id('property',g) FROM generate_series(1,10) g)),
   (SELECT count(*)::int FROM rooms WHERE id IN (SELECT pg_temp.demo_id('room',g) FROM generate_series(1,50) g)),
   (SELECT count(*)::int FROM contracts WHERE id IN (SELECT pg_temp.demo_id('contract',g) FROM generate_series(1,30) g)),
   (SELECT count(*)::int FROM invoices WHERE id IN (SELECT pg_temp.demo_id('invoice',g) FROM generate_series(1,80) g)),
   (SELECT count(*)::int FROM tickets WHERE id IN (SELECT pg_temp.demo_id('ticket',g) FROM generate_series(1,30) g))
 ] INTO before_counts;
 IF before_counts=ARRAY[300,10,50,30,80,30] THEN
   RAISE NOTICE 'Bộ dữ liệu mẫu đã có đầy đủ. Không thêm trùng.'; RETURN;
 ELSIF before_counts<>ARRAY[0,0,0,0,0,0] THEN
   RAISE EXCEPTION 'Bộ dữ liệu mẫu đã có một phần: %. Không sửa hoặc ghi đè; cần kiểm tra trước.',before_counts;
 END IF;
 PERFORM set_config('smartrent.user_id',actor::text,true);
 first_month:=(date_trunc('month',current_date)-interval '2 months')::date;
 INSERT INTO files(id,uploaded_by,storage_key,file_name,content_type,byte_size,visibility,purpose,scan_status,sha256)
 VALUES(attachment,actor,replace(attachment::text,'-',''),'hop-dong-minh-hoa.pdf','application/pdf',
   (cfg->>'fileBytes')::bigint,'private','contract_signed','clean',cfg->>'fileSha256');

 -- 300 tài khoản khách riêng biệt, cùng mật khẩu demo nhưng mỗi tài khoản có salt/hash riêng.
 FOR i IN 1..300 LOOP
   full_name:=surnames[1+(i-1)%20]||' '||middles[1+((i-1)/20)%5]||' '||given_names[1+(i-1)/100];
   INSERT INTO users(id,role,code,display_name,email,password_hash,login_enabled,phone,date_of_birth,
     address_line,locality,province,notes,email_verified_at,accepted_terms_at)
   VALUES(pg_temp.demo_id('user',i),'user','DEMO1-KH'||lpad(i::text,3,'0'),full_name,
     'demo'||lpad(i::text,3,'0')||'@smartrent.example.test',cfg->'passwordHashes'->>(i-1),true,
     '099'||lpad(i::text,7,'0'),CASE WHEN i%10=0 THEN NULL ELSE make_date(1980+i%25,1+i%12,1+i%27) END,
     'Địa chỉ khách minh họa '||i,'Thông tin mẫu','Thành phố Hồ Chí Minh','DEMO-LARGE-V1: Hồ sơ giả lập để phát triển local.',now(),now());
 END LOOP;
 amenities:='[{"code":"WIFI","name":"Wi-Fi","icon":"wifi"},{"code":"AC","name":"Máy lạnh","icon":"snow"},
   {"code":"KITCHEN","name":"Bếp riêng","icon":"fire"},{"code":"PARKING","name":"Chỗ để xe","icon":"bicycle"},
   {"code":"BALCONY","name":"Ban công","icon":"flower1"},{"code":"SECURITY","name":"Camera an ninh","icon":"camera-video"}]';

 -- Mỗi cơ sở có 5 phòng; giá được chốt lại trong hợp đồng khi nhận phòng.
 FOR p IN 1..10 LOOP
   property:=pg_temp.demo_id('property',p); address:=cfg->'addresses'->(p-1);
   charges:=jsonb_build_array(
     jsonb_build_object('id','rent','code','RENT','name','Tiền phòng','category','rent','unit','tháng','method','fixed','cycle','monthly','unitPrice',1800000+p*120000,'effectiveFrom',first_month),
     jsonb_build_object('id','electric','code','ELECTRICITY','name','Tiền điện','category','electricity','unit','kWh','method','metered','cycle','monthly','unitPrice',4000,'effectiveFrom',first_month),
     jsonb_build_object('id','water','code','WATER','name','Tiền nước','category','water','unit','m³','method','metered','cycle','monthly','unitPrice',20000,'effectiveFrom',first_month),
     jsonb_build_object('id','internet','code','INTERNET','name','Internet','category','service','unit','tháng','method','fixed','cycle','monthly','unitPrice',100000,'effectiveFrom',first_month),
     jsonb_build_object('id','service','code','SERVICE','name','Phí dịch vụ','category','service','unit','tháng','method','fixed','cycle','monthly','unitPrice',50000,'effectiveFrom',first_month));
   INSERT INTO properties(id,code,name,address_line,locality,province,address_details,description,amenity_options,rates,invoice_day,due_after_days)
   VALUES(property,'DEMO1-CS'||lpad(p::text,2,'0'),'SmartRent Mẫu '||lpad(p::text,2,'0')||' - '||(address->>'locality'),
     address->>'line',address->>'locality',address->>'province',address,
     'DEMO-LARGE-V1: Cơ sở minh họa, địa chỉ và giá thuê dùng để kiểm tra giao diện; không phải tin cho thuê thật.',amenities,charges,1,5);
   FOR slot IN 1..5 LOOP
     room:=pg_temp.demo_id('room',(p-1)*5+slot); rent:=1800000+p*120000+slot*180000;
     charges:=jsonb_set(charges,'{0,unitPrice}',to_jsonb(rent));
     INSERT INTO rooms(id,property_id,code,name,floor_label,area_m2,capacity,room_type_code,room_type_name,description,
       rules_text,required_deposit,operating_status,status_reason,listing_slug,listing_title,listing_description,listing_status,published_at,amenities,rates)
     VALUES(room,property,'D'||lpad(p::text,2,'0')||lpad(slot::text,2,'0'),'Phòng mẫu '||lpad(p::text,2,'0')||'-'||slot,
       'Tầng '||(1+(slot-1)/2),18+p+slot*2,2+slot%3,
       (ARRAY['STANDARD','STUDIO','LOFT'])[1+slot%3],(ARRAY['Phòng tiêu chuẩn','Phòng studio','Phòng gác lửng'])[1+slot%3],
       'DEMO-LARGE-V1: Phòng minh họa để thử tìm kiếm, lọc giá, hợp đồng và tính điện nước.','Giữ vệ sinh; bảo quản tài sản; thanh toán đúng hạn.',rent,
       CASE WHEN slot<5 THEN 'available' WHEN p<=5 THEN 'reserved' WHEN p<=8 THEN 'maintenance' ELSE 'inactive' END,
       CASE WHEN slot=5 THEN 'DEMO-LARGE-V1: '||CASE WHEN p<=5 THEN 'Đang cọc giữ phòng' WHEN p<=8 THEN 'Đang bảo trì' ELSE 'Tạm ngừng sử dụng' END END,
       'demo-large-phong-'||p||'-'||slot,'Phòng mẫu '||p||'-'||slot||' - SmartRent',
       'Dữ liệu minh họa local. Phòng có Wi-Fi, bếp và chỗ để xe; không phải tin cho thuê thực tế.',
       CASE WHEN slot=4 THEN 'published' ELSE 'hidden' END,CASE WHEN slot=4 THEN now() END,
       CASE WHEN slot%2=0 THEN amenities ELSE amenities-4-1 END,charges);
   END LOOP;
 END LOOP;

 -- 30 hợp đồng đang ở, mỗi hợp đồng một đại diện và một người ở cùng; không dùng tài khoản có sẵn.
 FOR i IN 1..30 LOOP
   p:=1+(i-1)/3; slot:=1+(i-1)%3; room:=pg_temp.demo_id('room',(p-1)*5+slot);
   customer:=pg_temp.demo_id('user',i); lease:=pg_temp.demo_id('contract',i); property:=pg_temp.demo_id('property',p);
   SELECT rates,required_deposit INTO charges,rent FROM rooms WHERE id=room;
   electric:=1000+i*40; water:=100+i*4;
   previous_at:=first_month::timestamp AT TIME ZONE 'Asia/Ho_Chi_Minh';
   end_date:=CASE WHEN i<=5 THEN current_date+i*5 ELSE (first_month+interval '1 year')::date+(i%3)*30 END;
   INSERT INTO contracts(id,code,room_id,user_id,starts_on,move_in_on,initial_readings,occupants,checkin_handover,versions)
   VALUES(lease,'DEMO1-CON'||lpad(i::text,3,'0'),room,customer,first_month,first_month,
     jsonb_build_object('electricity',jsonb_build_object('value',electric,'observedAt',previous_at),'water',jsonb_build_object('value',water,'observedAt',previous_at)),
     jsonb_build_array(jsonb_build_object('userId',pg_temp.demo_id('user',30+i),'joinedOn',first_month,'relationship','Ở cùng')),
     jsonb_build_object('notes','DEMO-LARGE-V1: Bàn giao minh họa; tài sản hoạt động bình thường.'),
     jsonb_build_array(jsonb_build_object('id',gen_random_uuid(),'versionNo',1,'effectiveFrom',first_month,'endsOn',end_date,
       'requiredDeposit',rent,'invoiceDay',1,'dueAfterDays',5,'termsText','DEMO-LARGE-V1: Hợp đồng và chữ ký mô phỏng, không có giá trị pháp lý.',
       'signedAt',previous_at,'signedBy',actor,'fileIds',jsonb_build_array(attachment),'rates',charges,
       'partiesSnapshot',jsonb_build_object('customer',(SELECT display_name FROM users WHERE id=customer),'landlord','SmartRent - Dữ liệu minh họa'))));
   INSERT INTO payments(code,user_id,contract_id,kind,amount,method,status,confirmed_at,confirmed_by,received_at,notes)
   VALUES('DEMO1-COC'||lpad(i::text,3,'0'),customer,lease,'deposit_receipt',rent,'cash','confirmed',previous_at,actor,previous_at,
     'DEMO-LARGE-V1: Tiền cọc tiền mặt mô phỏng, không phải giao dịch ngân hàng.');

   -- 20 hợp đồng có 3 kỳ, 10 hợp đồng có 2 kỳ: tổng đúng 80 hóa đơn. Chỉ số nối tiếp, không ghi trùng điện nước.
   FOR j IN 0..CASE WHEN i<=20 THEN 2 ELSE 1 END LOOP
     n:=n+1; invoice:=pg_temp.demo_id('invoice',n);
     from_day:=(first_month+make_interval(months=>j))::date;
     to_day:=least((from_day+interval '1 month')::date,current_date+1);
     reading_from:=previous_at;
     reading_to:=least((from_day+interval '1 month')::timestamptz,now());
     electric_use:=60+(i*7+j*13)%70; water_use:=3+(i+j)%6;
     days_used:=to_day-from_day; days_in_month:=(from_day+interval '1 month')::date-from_day;
     INSERT INTO billing_periods(id,property_id,month_start) VALUES(pg_temp.demo_id('period',p*10+j),property,from_day)
       ON CONFLICT(property_id,month_start) DO NOTHING;
     SELECT id INTO period FROM billing_periods WHERE property_id=property AND month_start=from_day;
     lines:=jsonb_build_array(
       jsonb_build_object('id','rent','code','RENT','category','rent','description','Tiền phòng '||to_char(from_day,'MM/YYYY'),'unit','tháng','quantity',1,'unitPrice',rent,'numerator',days_used,'denominator',days_in_month),
       jsonb_build_object('id','electric','code','ELECTRICITY','category','electricity','description','Tiền điện','unit','kWh','quantity',electric_use,'unitPrice',4000),
       jsonb_build_object('id','water','code','WATER','category','water','description','Tiền nước','unit','m³','quantity',water_use,'unitPrice',20000),
       jsonb_build_object('id','internet','code','INTERNET','category','service','description','Internet','unit','tháng','quantity',1,'unitPrice',100000,'numerator',days_used,'denominator',days_in_month),
       jsonb_build_object('id','service','code','SERVICE','category','service','description','Phí dịch vụ','unit','tháng','quantity',1,'unitPrice',50000,'numerator',days_used,'denominator',days_in_month));
     INSERT INTO invoices(id,code,contract_id,period_id,status,service_from,service_to,electricity_start,electricity_end,
       electricity_from_at,electricity_to_at,water_start,water_end,water_from_at,water_to_at,lines,issued_on,due_on,issued_by,issued_at,notes)
     VALUES(invoice,next_code('HD'),lease,period,'issued',from_day,to_day,electric,electric+electric_use,reading_from,reading_to,
       water,water+water_use,reading_from,reading_to,lines,least(to_day,current_date),least(to_day,current_date)+5,actor,
       least(reading_to,now()),'DEMO-LARGE-V1: Hóa đơn minh họa cho kỳ '||to_char(from_day,'MM/YYYY')) RETURNING total_amount INTO issue_total;
     electric:=electric+electric_use; water:=water+water_use; previous_at:=reading_to;
     -- 20 hóa đơn trả đủ, 10 trả một phần, 50 chưa thanh toán. Chỉ ghi sổ tiền mặt mẫu.
     IF (j=0 AND i<=20) OR (j=1 AND i<=10) THEN
       IF j=1 THEN issue_total:=floor(issue_total/2); END IF;
       INSERT INTO payments(code,user_id,contract_id,intended_invoice_id,amount,method,status,confirmed_at,confirmed_by,received_at,allocations,notes)
       VALUES('DEMO1-PT'||lpad(n::text,3,'0'),customer,lease,invoice,issue_total,'cash','confirmed',now(),actor,
         now()-make_interval(days=>i%7),jsonb_build_array(jsonb_build_object('invoiceId',invoice,'amount',issue_total)),
         'DEMO-LARGE-V1: Khoản thu tiền mặt mô phỏng, không phải giao dịch ngân hàng.');
     END IF;
     INSERT INTO notifications(recipient_id,event_key,title,body,url,created_at)
     VALUES(customer,'demo-large-v1:invoice:'||invoice,'Hóa đơn minh họa mới','Đã tạo hóa đơn mẫu cho phòng đang thuê.','/invoices/'||invoice,least(reading_to,now()));
   END LOOP;

   category:=categories[1+(i-1)%4]; subject:=subjects[1+(i-1)%4]; ticket_status:=states[1+(i-1)%6]; opened:=now()-make_interval(days=>2+i%9);
   INSERT INTO tickets(id,code,room_id,contract_id,category_code,reported_by,assigned_to,title,description,priority,status,
     due_at,waiting_reason,resolution_notes,resolved_at,closed_at,messages,history,created_at)
   VALUES(pg_temp.demo_id('ticket',i),'DEMO1-TK'||lpad(i::text,3,'0'),room,lease,category,customer,
     CASE WHEN ticket_status<>'new' THEN actor END,subject,
     'DEMO-LARGE-V1: '||subject||'. Nhờ chủ trọ kiểm tra và hỗ trợ trong giờ hành chính.',
     (ARRAY['low','normal','high','urgent'])[1+(i-1)%4],ticket_status,opened+interval '2 days',
     CASE WHEN ticket_status='waiting' THEN 'Đang chờ vật tư thay thế - dữ liệu minh họa.' END,
     CASE WHEN ticket_status IN ('resolved','closed') THEN 'Đã kiểm tra và khắc phục trong tình huống minh họa.' END,
     CASE WHEN ticket_status IN ('resolved','closed') THEN opened+interval '1 day' END,
     CASE WHEN ticket_status='closed' THEN opened+interval '36 hours' END,
     jsonb_build_array(jsonb_build_object('id',gen_random_uuid(),'authorId',customer,'body','Nhờ chủ trọ hỗ trợ sự cố này. (Dữ liệu minh họa)',
       'createdAt',opened,'isInternal',false,'fileIds','[]'::jsonb))||
       CASE WHEN ticket_status<>'new' THEN jsonb_build_array(jsonb_build_object('id',gen_random_uuid(),'authorId',actor,'body','Đã tiếp nhận và đang phối hợp xử lý. (Dữ liệu minh họa)',
         'createdAt',opened+interval '1 hour','isInternal',false,'fileIds','[]'::jsonb)) ELSE '[]'::jsonb END,
     jsonb_build_array(jsonb_build_object('id',gen_random_uuid(),'kind','create','at',opened,'from',NULL,'to','new','actorId',customer))||
       CASE WHEN ticket_status<>'new' THEN jsonb_build_array(jsonb_build_object('id',gen_random_uuid(),'kind','status','at',opened+interval '1 hour','from','new','to',ticket_status,'actorId',actor,'assignedTo',actor,'reason','Tình huống minh họa')) ELSE '[]'::jsonb END,opened);
   INSERT INTO notifications(recipient_id,event_key,title,body,url,created_at)
   VALUES(actor,'demo-large-v1:ticket:'||i,'Ticket minh họa mới',subject,'/admin/tickets/'||pg_temp.demo_id('ticket',i),opened);
 END LOOP;
 IF n<>80 THEN RAISE EXCEPTION 'Sai số lượng hóa đơn: %',n; END IF;
END $$;

-- Buộc kiểm tra tài chính và toàn bộ constraint deferred trước khi COMMIT.
SET CONSTRAINTS ALL IMMEDIATE;
DO $$ BEGIN
 IF (SELECT count(*) FROM contracts c JOIN rooms r ON r.id=c.room_id WHERE c.id IN (SELECT pg_temp.demo_id('contract',g) FROM generate_series(1,30) g)
       AND c.status='active' AND r.operating_status='available' AND r.listing_status='hidden')<>30 THEN
   RAISE EXCEPTION 'Trạng thái phòng đang ở hoặc hợp đồng chưa nhất quán.';
 END IF;
 IF (SELECT count(*) FROM invoices WHERE id IN (SELECT pg_temp.demo_id('invoice',g) FROM generate_series(1,80) g) AND status='issued')<>80 THEN
   RAISE EXCEPTION 'Bộ hóa đơn chưa có đủ 80 hóa đơn đã phát hành.';
 END IF;
 IF EXISTS(SELECT 1 FROM v_invoice_balances WHERE id IN (SELECT pg_temp.demo_id('invoice',g) FROM generate_series(1,80) g) AND outstanding_amount<0) THEN
   RAISE EXCEPTION 'Hóa đơn mẫu bị thu vượt số tiền.';
 END IF;
END $$;
COMMIT;

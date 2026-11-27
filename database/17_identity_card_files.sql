-- Ảnh CCCD 2 mặt của khách: thêm loại tệp riêng tư identity_card và kiểm tra tham chiếu trong users.identity_documents.
-- Không thêm bảng hay cột. Chạy bằng owner trên database đã cài; chạy lại nhiều lần không đổi dữ liệu.
BEGIN;
SET LOCAL search_path=smartrent,public;
ALTER TABLE smartrent.files DROP CONSTRAINT IF EXISTS files_purpose_check;
ALTER TABLE smartrent.files ADD CONSTRAINT files_purpose_check
  CHECK (purpose IN ('avatar','room_image','contract_signed','contract_attachment','payment_proof','ticket','identity_card','other'));

CREATE OR REPLACE FUNCTION smartrent.protect_user() RETURNS trigger LANGUAGE plpgsql AS $$
#variable_conflict use_column
BEGIN
 IF TG_OP='DELETE' THEN
  IF OLD.role='admin' THEN RAISE EXCEPTION 'cannot_delete_admin' USING ERRCODE='23514'; END IF;
  IF EXISTS(SELECT 1 FROM contracts c,jsonb_array_elements(c.occupants) x WHERE x->>'userId'=OLD.id::text) THEN
   RAISE EXCEPTION 'user_is_contract_occupant' USING ERRCODE='23514'; END IF;
  RETURN OLD;
 END IF;
 IF TG_OP='UPDATE' THEN
  IF NEW.role<>OLD.role THEN RAISE EXCEPTION 'role_is_immutable' USING ERRCODE='23514'; END IF;
  IF NEW.password_hash IS DISTINCT FROM OLD.password_hash OR NOT NEW.is_active OR NOT NEW.login_enabled THEN
   NEW.security_stamp=gen_random_uuid();
   UPDATE auth_tokens SET revoked_at=coalesce(revoked_at,now()) WHERE user_id=OLD.id;
  END IF;
  -- Ảnh CCCD là tệp riêng tư loại identity_card đã qua kiểm tra định dạng; không gắn tệp khác vào giấy tờ.
  IF NEW.identity_documents IS DISTINCT FROM OLD.identity_documents AND EXISTS(
   SELECT 1 FROM jsonb_array_elements(NEW.identity_documents) d, unnest(ARRAY[d->>'frontFileId',d->>'backFileId']) fid
   WHERE fid IS NOT NULL AND NOT EXISTS(SELECT 1 FROM files f WHERE f.id=fid::uuid AND f.purpose='identity_card' AND f.visibility='private' AND f.scan_status='clean')) THEN
   RAISE EXCEPTION 'invalid_identity_file' USING ERRCODE='23514'; END IF;
 END IF;
 NEW.updated_at=now(); RETURN NEW;
END $$;
COMMIT;

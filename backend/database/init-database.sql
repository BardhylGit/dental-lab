-- DentalLab — database initialization (D029)
--
-- Creates the application user "dentallab" (not a superuser) and the database "dentallab" it owns.
-- The same user runs the application, the explicit migrations and the backups.
--
-- Run once per server as a PostgreSQL superuser, connected to the "postgres" database:
--
--   psql -U postgres -d postgres -f init-database.sql
--   psql -U postgres -d postgres -c "\password dentallab"
--
-- The password is set interactively, so it never appears in files, shell history or process lists.
-- Existing roles and databases are not changed: both statements fail if the object already exists.

CREATE ROLE dentallab LOGIN NOSUPERUSER NOCREATEDB NOCREATEROLE NOREPLICATION;

CREATE DATABASE dentallab
    OWNER dentallab
    ENCODING 'UTF8'
    TEMPLATE template0;

-- Only the owner may connect or create temporary tables; other roles get nothing by default.
REVOKE ALL ON DATABASE dentallab FROM PUBLIC;

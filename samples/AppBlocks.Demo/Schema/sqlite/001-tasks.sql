CREATE TABLE IF NOT EXISTS AppBlocksDemoTasks (id INTEGER PRIMARY KEY AUTOINCREMENT, title TEXT NOT NULL);
INSERT INTO AppBlocksDemoTasks (title) SELECT 'A task from a normal content page' WHERE NOT EXISTS (SELECT 1 FROM AppBlocksDemoTasks);

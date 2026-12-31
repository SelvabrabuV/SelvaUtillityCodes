package com.selva.peram.data

import android.content.Context
import androidx.room.Dao
import androidx.room.Database
import androidx.room.Entity
import androidx.room.ForeignKey
import androidx.room.Index
import androidx.room.PrimaryKey
import androidx.room.Query
import androidx.room.Room
import androidx.room.RoomDatabase
import androidx.room.Transaction
import androidx.room.Upsert
import com.selva.peram.core.Observation
import kotlinx.coroutines.flow.Flow
import kotlinx.coroutines.flow.map
import kotlinx.coroutines.sync.Mutex
import kotlinx.coroutines.sync.withLock
import kotlinx.serialization.json.Json

@Entity(tableName = "session")
data class SessionRow(@PrimaryKey val id: String, val status: String, val updatedAt: Long, val json: String)

@Entity(
    tableName = "observation",
    primaryKeys = ["sessionId", "id"],
    foreignKeys = [ForeignKey(entity = SessionRow::class, parentColumns = ["id"], childColumns = ["sessionId"], onDelete = ForeignKey.CASCADE)],
    indices = [Index("sessionId")],
)
data class ObservationRow(val sessionId: String, val id: String, val json: String)

/** Sessions deleted here whose cached searches must still be deleted on the computer. */
@Entity(tableName = "pending_delete")
data class PendingDelete(@PrimaryKey val sessionId: String)

@Dao
interface PeramDao {
    @Query("SELECT * FROM session ORDER BY updatedAt DESC")
    fun sessions(): Flow<List<SessionRow>>

    @Query("SELECT * FROM session WHERE id = :id")
    suspend fun session(id: String): SessionRow?

    @Query("SELECT * FROM observation WHERE sessionId = :id")
    suspend fun observations(id: String): List<ObservationRow>

    @Upsert
    suspend fun upsert(row: SessionRow)

    @Upsert
    suspend fun upsert(rows: List<ObservationRow>)

    @Query("DELETE FROM observation WHERE sessionId = :id")
    suspend fun clearObservations(id: String)

    @Query("DELETE FROM session WHERE id = :id")
    suspend fun deleteSession(id: String)

    @Upsert
    suspend fun upsert(row: PendingDelete)

    @Query("SELECT sessionId FROM pending_delete")
    suspend fun pendingDeletes(): List<String>

    @Query("DELETE FROM pending_delete WHERE sessionId = :id")
    suspend fun clearPending(id: String)

    @Transaction
    suspend fun save(session: SessionRow, observations: List<ObservationRow>) {
        upsert(session)
        clearObservations(session.id)
        upsert(observations)
    }

    @Transaction
    suspend fun delete(id: String) {
        deleteSession(id)
        upsert(PendingDelete(id))
    }
}

/** Version 1. Later schema changes need a Migration; the exported schema in app/schemas is the reference. */
@Database(entities = [SessionRow::class, ObservationRow::class, PendingDelete::class], version = 1)
abstract class PeramDb : RoomDatabase() {
    abstract fun dao(): PeramDao

    companion object {
        fun open(context: Context): PeramDb = Room.databaseBuilder(context, PeramDb::class.java, "peram.db").build()
    }
}

class Store(private val dao: PeramDao) {
    private val json = Json { ignoreUnknownKeys = true }

    /** Keeps writes in the order they were made, so an old save cannot land after a newer one or after a delete. */
    private val writing = Mutex()

    val sessions: Flow<List<Session>> = dao.sessions().map { rows -> rows.map { json.decodeFromString(Session.serializer(), it.json) } }

    suspend fun load(id: String): Pair<Session, List<Observation>>? {
        val row = dao.session(id) ?: return null
        return json.decodeFromString(Session.serializer(), row.json) to
            dao.observations(id).map { json.decodeFromString(Observation.serializer(), it.json) }
    }

    suspend fun save(session: Session, observations: List<Observation>) = writing.withLock { dao.save(
        SessionRow(session.id, session.status.name, session.updatedAt, json.encodeToString(Session.serializer(), session)),
        observations.map { ObservationRow(session.id, it.id, json.encodeToString(Observation.serializer(), it)) },
    ) }

    suspend fun delete(id: String) = writing.withLock { dao.delete(id) }
    suspend fun pendingDeletes(): List<String> = dao.pendingDeletes()
    suspend fun clearPending(id: String) = dao.clearPending(id)
}

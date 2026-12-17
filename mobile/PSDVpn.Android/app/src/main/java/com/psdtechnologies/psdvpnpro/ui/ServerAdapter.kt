package com.psdtechnologies.psdvpnpro.ui

import android.view.LayoutInflater
import android.view.View
import android.view.ViewGroup
import androidx.core.content.ContextCompat
import androidx.recyclerview.widget.DiffUtil
import androidx.recyclerview.widget.ListAdapter
import androidx.recyclerview.widget.RecyclerView
import com.psdtechnologies.psdvpnpro.R
import com.psdtechnologies.psdvpnpro.data.ServerLocation
import com.psdtechnologies.psdvpnpro.databinding.ItemServerBinding

class ServerAdapter(
    private var selectedServerId: String,
    private var favoriteIds: Set<String> = emptySet(),
    private val onServerSelected: (ServerLocation) -> Unit,
    private val onFavoriteToggled: (ServerLocation) -> Unit = {}
) : ListAdapter<ServerLocation, ServerAdapter.ServerViewHolder>(DiffCallback) {

    fun setSelectedServerId(serverId: String) {
        if (selectedServerId == serverId) return
        val previousId = selectedServerId
        selectedServerId = serverId
        for (i in 0 until itemCount) {
            val id = getItem(i).id
            if (id == previousId || id == selectedServerId) {
                notifyItemChanged(i)
            }
        }
    }

    fun setFavoriteServerIds(ids: Set<String>) {
        favoriteIds = ids.toSet()
        notifyDataSetChanged()
    }

    override fun onCreateViewHolder(parent: ViewGroup, viewType: Int): ServerViewHolder {
        val binding = ItemServerBinding.inflate(
            LayoutInflater.from(parent.context),
            parent,
            false
        )
        return ServerViewHolder(binding)
    }

    override fun onBindViewHolder(holder: ServerViewHolder, position: Int) {
        val item = getItem(position)
        holder.bind(
            server = item,
            isSelected = item.id == selectedServerId,
            isFavorite = item.id in favoriteIds
        )
    }

    inner class ServerViewHolder(
        private val binding: ItemServerBinding
    ) : RecyclerView.ViewHolder(binding.root) {

        fun bind(server: ServerLocation, isSelected: Boolean, isFavorite: Boolean) {
            val ctx = binding.root.context
            binding.tvCountryCode.text = server.countryCode
            binding.tvServerName.text = server.displayTitle()
            binding.tvServerDetails.text = "${server.latencyMs} ms | Load ${server.loadPercent}%"
            binding.tvServerStatus.text = server.statusLabel()
            binding.tvServerStatus.setTextColor(
                ContextCompat.getColor(
                    ctx,
                    if (server.isVerifiedWorking) R.color.psd_connected else R.color.psd_on_surface_variant
                )
            )
            binding.tvSelectedTag.visibility = if (isSelected) View.VISIBLE else View.GONE

            binding.btnFavorite.setImageResource(
                if (isFavorite) R.drawable.ic_star_filled else R.drawable.ic_star_outline
            )
            binding.btnFavorite.setOnClickListener {
                onFavoriteToggled(server)
            }

            val strokeColor = if (isSelected) {
                ContextCompat.getColor(ctx, R.color.psd_primary)
            } else {
                ContextCompat.getColor(ctx, R.color.psd_surface_variant)
            }
            binding.cardServer.strokeColor = strokeColor
            binding.cardServer.strokeWidth = if (isSelected) 3 else 1

            binding.root.setOnClickListener {
                onServerSelected(server)
            }
        }
    }

    companion object {
        private val DiffCallback = object : DiffUtil.ItemCallback<ServerLocation>() {
            override fun areItemsTheSame(oldItem: ServerLocation, newItem: ServerLocation): Boolean {
                return oldItem.id == newItem.id
            }

            override fun areContentsTheSame(oldItem: ServerLocation, newItem: ServerLocation): Boolean {
                return oldItem == newItem
            }
        }
    }
}
